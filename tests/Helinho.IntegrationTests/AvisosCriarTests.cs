using System.Text.Json;
using Helinho.Application.Abstractions;
using Helinho.Application.Push;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Helinho.IntegrationTests;

/// <summary>
/// Issue #458: casos de uso do aviso manual (ADR-0010 §7). Sem host web, banco próprio por teste; horários de Brasília (UTC−3).
/// </summary>
[Collection(PostgresCollection.Name)]
public class AvisosCriarTests(PostgresFixture postgres)
{
    private static readonly DateOnly Day = new(2026, 12, 11);
    private readonly string _database = $"avisos_{Guid.NewGuid():N}";
    private readonly Clock _clock = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset At(int hour, int minute = 0, int day = 0) => PushRules.At(Day.AddDays(day), new TimeSpan(hour, minute, 0));

    private AppDbContext NewContext(ICurrentUser user) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = _database }.ConnectionString).Options, user);

    private async Task<NoticeResult> CreateAsync(FakeUser user, Guid? unit, string? body, bool enabled = true, int limit = CreateNotice.DailyLimit)
    {
        await using var db = NewContext(user);
        return await CreateNotice.HandleAsync(db, new JobQueue(db, _clock), user, _clock, new Availability(enabled, limit), unit, body, Ct);
    }

    private async Task<(Guid A, Guid B)> SeedUnitsAsync()
    {
        await using var db = NewContext(new FakeUser(RoleNames.Master, null));
        await db.Database.MigrateAsync(Ct);
        var (a, b) = (new Unit("Unidade A Sintética"), new Unit("Unidade B Sintética"));
        db.AddRange(a, b);
        await db.SaveChangesAsync(Ct);
        return (a.Id, b.Id);
    }

    [Fact]
    public async Task Grava_o_aviso_e_o_trabalho_com_a_primeira_tentativa_no_envio_cinco_minutos_depois()
    {
        var (a, _) = await SeedUnitsAsync();
        _clock.Now = At(10, 0);

        var result = await CreateAsync(new FakeUser(RoleNames.Admin, a), unit: null, "Oficina de robótica amanhã!");

        Assert.Equal(NoticeStatus.Done, result.Status);
        await using var db = NewContext(new FakeUser(RoleNames.Master, null));
        var notice = await db.PushNotices.SingleAsync(Ct);
        var job = await db.QueueJobs.SingleAsync(Ct);
        Assert.Equal(At(10, 5), notice.SendAt);
        Assert.Equal((PushRules.FanoutJobType, notice.SendAt, notice.Id), (job.Type, job.NextAttemptAt, job.SubjectId));
        Assert.Equal($"push.fanout:notice:{notice.Id}", job.IdempotencyKey);
        using var payload = JsonDocument.Parse(job.Payload); // jsonb reformata o texto: confere pelo conteúdo
        Assert.Equal(("notice", notice.Id.ToString(), 1), (payload.RootElement.GetProperty("trigger").GetString(),
            payload.RootElement.GetProperty("ref").GetString(), payload.RootElement.GetProperty("v").GetInt32()));
        Assert.Equal(3, payload.RootElement.EnumerateObject().Count());
        Assert.Equal(At(10, 5) + PushRules.NoticeLifetime, job.ExpiresAt);
    }

    [Theory]
    [InlineData(18, 54, 0, 18, 59)]   // 18:59 ainda está na janela
    [InlineData(18, 55, 1, 9, 0)]     // 19:00 já não está: 9h do dia seguinte
    [InlineData(22, 0, 1, 9, 0)]
    [InlineData(3, 0, 0, 9, 0)]       // antes das 9h do mesmo dia
    public async Task Fora_da_janela_o_envio_espera_as_9h(int hour, int minute, int addDays, int sendHour, int sendMinute)
    {
        var (a, _) = await SeedUnitsAsync();
        _clock.Now = At(hour, minute);

        var result = await CreateAsync(new FakeUser(RoleNames.Admin, a), null, "Recado sintético");

        Assert.Equal(At(sendHour, sendMinute, addDays), result.SendAt);
    }

    [Fact]
    public async Task Administrador_grava_na_propria_unidade_e_ignora_a_do_formulario()
    {
        var (a, b) = await SeedUnitsAsync();
        _clock.Now = At(10);

        await CreateAsync(new FakeUser(RoleNames.Admin, a), unit: b, "Recado da unidade A");

        await using var db = NewContext(new FakeUser(RoleNames.Master, null));
        Assert.Equal(a, (await db.PushNotices.SingleAsync(Ct)).UnitId);
    }

    [Fact]
    public async Task Master_escolhe_uma_unidade_ou_todas_e_unidade_inexistente_e_recusada()
    {
        var (a, _) = await SeedUnitsAsync();
        _clock.Now = At(10);
        var master = new FakeUser(RoleNames.Master, null);

        Assert.Equal(NoticeStatus.Done, (await CreateAsync(master, a, "Para a unidade A")).Status);
        Assert.Equal(NoticeStatus.Done, (await CreateAsync(new FakeUser(RoleNames.Master, null), null, "Para todas")).Status);
        Assert.Equal(NoticeStatus.Invalid, (await CreateAsync(master, Guid.NewGuid(), "Para ninguém")).Status);

        await using var db = NewContext(master);
        Assert.Equal([a, null], [.. (await db.PushNotices.OrderBy(n => n.CreatedAt).ToListAsync(Ct)).Select(n => n.UnitId)]);
    }

    [Theory]
    [InlineData(RoleNames.Student)]
    [InlineData("")]
    public async Task Aluno_e_quem_nao_tem_papel_nunca_enviam(string role)
    {
        var (a, _) = await SeedUnitsAsync();
        _clock.Now = At(10);

        Assert.Equal(NoticeStatus.Forbidden, (await CreateAsync(new FakeUser(role, a), a, "Recado sintético")).Status);
        Assert.Equal(NoticeStatus.Forbidden, (await CreateAsync(new FakeUser(RoleNames.Admin, null), null, "Admin sem unidade")).Status);
        await using var db = NewContext(new FakeUser(RoleNames.Master, null));
        Assert.Equal((0, 0), (await db.PushNotices.CountAsync(Ct), await db.QueueJobs.CountAsync(Ct)));
    }

    [Fact]
    public async Task Texto_recusado_nao_grava_nada_e_Off_nao_grava_nada()
    {
        var (a, _) = await SeedUnitsAsync();
        _clock.Now = At(10);
        var admin = new FakeUser(RoleNames.Admin, a);

        var bad = await CreateAsync(admin, null, "veja www.exemplo");
        var off = await CreateAsync(admin, null, "Recado sintético", enabled: false);

        Assert.Equal(NoticeStatus.Invalid, bad.Status);
        Assert.NotNull(bad.Message);
        Assert.Equal(NoticeStatus.Off, off.Status);
        await using var db = NewContext(new FakeUser(RoleNames.Master, null));
        Assert.Equal((0, 0), (await db.PushNotices.CountAsync(Ct), await db.QueueJobs.CountAsync(Ct)));
    }

    [Fact]
    public async Task Limite_do_ambiente_vale_no_lugar_do_padrao_e_aparece_na_mensagem()
    {
        var (a, _) = await SeedUnitsAsync();
        _clock.Now = At(10);
        var (admin, master) = (new FakeUser(RoleNames.Admin, a), new FakeUser(RoleNames.Master, null));

        Assert.Equal(NoticeStatus.Done, (await CreateAsync(admin, null, "Primeiro", limit: 3)).Status);
        Assert.Equal(NoticeStatus.Done, (await CreateAsync(master, null, "Para todas", limit: 3)).Status);
        Assert.Equal(NoticeStatus.Done, (await CreateAsync(admin, null, "Terceiro", limit: 3)).Status); // o padrão (2) recusaria
        var fourth = await CreateAsync(admin, null, "Quarto", limit: 3);

        Assert.Equal(NoticeStatus.LimitReached, fourth.Status);
        Assert.Contains("até 3 recados por dia", fourth.Message, StringComparison.Ordinal);
        Assert.Equal(NoticeStatus.LimitReached, (await CreateAsync(master, null, "Todas de novo", limit: 3)).Status);
    }

    [Fact]
    public async Task Duas_por_unidade_por_dia_e_o_do_master_para_todas_conta_para_cada_unidade()
    {
        var (a, b) = await SeedUnitsAsync();
        _clock.Now = At(10);
        var (adminA, adminB, master) = (new FakeUser(RoleNames.Admin, a), new FakeUser(RoleNames.Admin, b), new FakeUser(RoleNames.Master, null));

        Assert.Equal(NoticeStatus.Done, (await CreateAsync(adminA, null, "Primeiro da A")).Status);
        Assert.Equal(NoticeStatus.Done, (await CreateAsync(master, null, "Para todas")).Status); // A: 2, B: 1
        Assert.Equal(NoticeStatus.LimitReached, (await CreateAsync(adminA, null, "Terceiro da A")).Status);
        Assert.Equal(NoticeStatus.LimitReached, (await CreateAsync(master, a, "Master na A")).Status);
        Assert.Equal(NoticeStatus.LimitReached, (await CreateAsync(master, null, "Todas de novo")).Status); // A estourou
        Assert.Equal(NoticeStatus.Done, (await CreateAsync(adminB, null, "Segundo da B")).Status); // B: 2
        Assert.Equal(NoticeStatus.LimitReached, (await CreateAsync(adminB, null, "Terceiro da B")).Status);

        _clock.Now = At(10, day: 1); // o dia seguinte começa de novo
        Assert.Equal(NoticeStatus.Done, (await CreateAsync(adminA, null, "Outro dia")).Status);
    }

    [Fact]
    public async Task Confirmacoes_simultaneas_do_mesmo_administrador_nao_passam_do_limite()
    {
        var (a, _) = await SeedUnitsAsync();
        _clock.Now = At(10);
        var admin = new FakeUser(RoleNames.Admin, a);

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(i => CreateAsync(admin, null, $"Recado simultâneo {i}")));

        Assert.Equal((2, 3), (results.Count(r => r.Status == NoticeStatus.Done), results.Count(r => r.Status == NoticeStatus.LimitReached)));
        await using var db = NewContext(new FakeUser(RoleNames.Master, null));
        Assert.Equal((2, 2), (await db.PushNotices.CountAsync(Ct), await db.QueueJobs.CountAsync(Ct)));
    }

    [Fact]
    public async Task Master_para_todas_e_administrador_da_unidade_ao_mesmo_tempo_nao_passam_do_limite()
    {
        var (a, _) = await SeedUnitsAsync();
        _clock.Now = At(10);
        var (admin, master) = (new FakeUser(RoleNames.Admin, a), new FakeUser(RoleNames.Master, null));

        var results = await Task.WhenAll(
            CreateAsync(master, null, "Todas 1"), CreateAsync(admin, null, "Unidade 1"),
            CreateAsync(master, null, "Todas 2"), CreateAsync(admin, null, "Unidade 2"));

        Assert.Equal(2, results.Count(r => r.Status == NoticeStatus.Done));
        Assert.Equal(2, results.Count(r => r.Status == NoticeStatus.LimitReached));
        await using var db = NewContext(new FakeUser(RoleNames.Master, null));
        Assert.Equal((2, 2), (await db.PushNotices.CountAsync(Ct), await db.QueueJobs.CountAsync(Ct)));
    }

    private sealed class FakeUser(string role, Guid? unitId) : ICurrentUser
    {
        public bool IsAuthenticated => role != "";

        public Guid? UserId { get; } = Guid.NewGuid();

        public Guid? UnitId => unitId;

        public bool IsInRole(string r) => r == role;
    }

    private sealed class Clock : IClock
    {
        public DateTimeOffset Now { get; set; }

        public DateTimeOffset UtcNow => Now;
    }

    private sealed record Availability(bool IsEnabled, int NoticeDailyLimit) : IPushAvailability;
}
