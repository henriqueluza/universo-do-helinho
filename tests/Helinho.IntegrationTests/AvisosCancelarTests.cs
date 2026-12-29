using System.Text.Json;
using Helinho.Application.Abstractions;
using Helinho.Application.Push;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Helinho.Infrastructure.Push;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Helinho.IntegrationTests;

/// <summary>
/// Issue #458: casos de uso do aviso manual (ADR-0010 §7). Sem host web, banco próprio por teste; horários de Brasília (UTC−3).
/// </summary>
[Collection(PostgresCollection.Name)]
public class AvisosCancelarTests(PostgresFixture postgres)
{
    private static readonly DateOnly Day = new(2026, 12, 11);
    private readonly string _database = $"avisos_{Guid.NewGuid():N}";
    private readonly Clock _clock = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset At(int hour, int minute = 0, int day = 0) => PushRules.At(Day.AddDays(day), new TimeSpan(hour, minute, 0));

    private AppDbContext NewContext(ICurrentUser user) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = _database }.ConnectionString).Options, user);

    private async Task<NoticeResult> CreateAsync(FakeUser user, Guid? unit, string? body, bool enabled = true)
    {
        await using var db = NewContext(user);
        return await CreateNotice.HandleAsync(db, new JobQueue(db, _clock), user, _clock, new Availability(enabled), unit, body, Ct);
    }

    private async Task<NoticeResult> CancelAsync(FakeUser user, Guid noticeId)
    {
        await using var db = NewContext(user);
        return await CancelNotice.HandleAsync(db, new JobQueue(db, _clock), user, _clock, noticeId, Ct);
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
    public async Task Cancelado_libera_a_vaga_e_o_trabalho_sai_da_fila()
    {
        var (a, _) = await SeedUnitsAsync();
        _clock.Now = At(10);
        var admin = new FakeUser(RoleNames.Admin, a);
        await CreateAsync(admin, null, "Primeiro");
        await CreateAsync(admin, null, "Segundo");
        await using var db = NewContext(new FakeUser(RoleNames.Master, null));
        var id = (await db.PushNotices.OrderBy(n => n.CreatedAt).FirstAsync(Ct)).Id;

        var cancelled = await CancelAsync(new FakeUser(RoleNames.Admin, a), id); // outro administrador da mesma unidade

        Assert.Equal(NoticeStatus.Done, cancelled.Status);
        var notice = await db.PushNotices.AsNoTracking().SingleAsync(n => n.Id == id, Ct);
        Assert.Equal(_clock.Now, notice.CancelledAt);
        Assert.Equal(QueueJobStatus.Cancelled, (await db.QueueJobs.AsNoTracking().SingleAsync(j => j.SubjectId == id, Ct)).Status);
        Assert.Equal(NoticeStatus.Done, (await CreateAsync(admin, null, "Terceiro")).Status);
        Assert.Equal(NoticeStatus.TooLate, (await CancelAsync(admin, id)).Status); // de novo: já cancelado
    }

    [Fact]
    public async Task Distribuicao_iniciada_vence_o_cancelamento()
    {
        var (a, _) = await SeedUnitsAsync();
        _clock.Now = At(10);
        var admin = new FakeUser(RoleNames.Admin, a);
        await CreateAsync(admin, null, "Já saindo");
        await using var db = NewContext(new FakeUser(RoleNames.Master, null));
        var id = (await db.PushNotices.SingleAsync(Ct)).Id;
        await db.Database.ExecuteSqlRawAsync("UPDATE \"QueueJobs\" SET \"Status\" = 'Processing'", Ct);

        var result = await CancelAsync(admin, id);

        Assert.Equal(NoticeStatus.TooLate, result.Status);
        Assert.Null((await db.PushNotices.AsNoTracking().SingleAsync(n => n.Id == id, Ct)).CancelledAt);
    }

    [Fact]
    public async Task Administrador_nao_cancela_aviso_de_outra_unidade_nem_o_de_todas()
    {
        var (a, b) = await SeedUnitsAsync();
        _clock.Now = At(10);
        await CreateAsync(new FakeUser(RoleNames.Admin, a), null, "Da unidade A");
        await CreateAsync(new FakeUser(RoleNames.Master, null), null, "Para todas");
        await using var db = NewContext(new FakeUser(RoleNames.Master, null));
        var ids = await db.PushNotices.Select(n => n.Id).ToListAsync(Ct);

        foreach (var id in ids)
        {
            Assert.Equal(NoticeStatus.NotFound, (await CancelAsync(new FakeUser(RoleNames.Admin, b), id)).Status);
        }

        Assert.Equal(0, await db.PushNotices.CountAsync(n => n.CancelledAt != null, Ct));
        Assert.Equal(2, await db.QueueJobs.CountAsync(j => j.Status == QueueJobStatus.Pending, Ct));
        Assert.Equal(NoticeStatus.Done, (await CancelAsync(new FakeUser(RoleNames.Master, null), ids[1])).Status);
    }

    [Fact]
    public async Task Lista_mostra_so_os_avisos_da_unidade_com_autor_e_situacao()
    {
        var (a, b) = await SeedUnitsAsync();
        _clock.Now = At(10);
        await CreateAsync(new FakeUser(RoleNames.Admin, a), null, "Da unidade A");
        await CreateAsync(new FakeUser(RoleNames.Admin, b), null, "Da unidade B");
        await CreateAsync(new FakeUser(RoleNames.Master, null), null, "Para todas");

        async Task<IReadOnlyList<NoticeRow>> ListAsync(FakeUser user)
        {
            await using var db = NewContext(user);
            return await ListNotices.HandleAsync(db, _clock, user, new Names(), new NoticeDeliveries(db), Ct);
        }

        var forA = await ListAsync(new FakeUser(RoleNames.Admin, a));
        Assert.Equal(["Da unidade A"], forA.Select(r => r.Body));
        Assert.Equal(["Unidade A Sintética"], forA.Select(r => r.Unit));
        Assert.Equal(NoticeState.Scheduled, forA[0].State);
        Assert.Equal(3, (await ListAsync(new FakeUser(RoleNames.Master, null))).Count);
        _clock.Now = At(10, 6);
        Assert.Equal(NoticeState.Sending, (await ListAsync(new FakeUser(RoleNames.Admin, a)))[0].State);
    }

    /// <summary>
    /// Homologação, 29/12/2026: o painel dizia "Enviado" com todas as entregas falhando. A situação do aviso que saiu vem dos
    /// trabalhos <c>push.deliver</c>: aceito pelo provedor, recusado, em parte, ainda saindo ou sem aparelho.
    /// </summary>
    [Fact]
    public async Task Situacao_do_aviso_que_saiu_vem_da_resposta_do_provedor()
    {
        var (a, _) = await SeedUnitsAsync();
        _clock.Now = At(10);
        var master = new FakeUser(RoleNames.Master, null);
        const string accepted = "Succeeded", refused = "Failed", waiting = "Pending";
        (string Body, string[] Deliveries, NoticeState Expected)[] cases =
        [
            ("Aceito", [accepted], NoticeState.Sent),
            ("Recusado", [refused], NoticeState.Failed),
            ("Em parte", [accepted, refused], NoticeState.Partial),
            ("Saindo", [accepted, waiting], NoticeState.Sending),
            ("Descartado", ["Discarded"], NoticeState.Failed),
            ("Sem aparelho", [], NoticeState.NoRecipients),
        ];
        await using (var db = NewContext(master))
        {
            var user = new AppUser { UserName = $"aluno-{Guid.NewGuid():N}", UnitId = a };
            db.Add(user); // o Identity gera o id ao rastrear
            var student = new Student(user.Id, a, "P-000001", "Aluno Fictício", "Rua Sintética, 1",
                new DateOnly(2016, 1, 1), "Responsável Fictício", "5A", Day);
            db.Add(student);
            var queue = new JobQueue(db, _clock);
            var notifications = new Dictionary<string, Guid>();
            foreach (var (body, deliveries, _) in cases)
            {
                var notice = new PushNotice(master.UserId!.Value, a, body, At(9), At(9));
                notice.MarkSent(At(9, 5), deliveries.Length == 0 ? 0 : 1);
                db.Add(notice);
                if (deliveries.Length == 0)
                {
                    continue;
                }

                var notification = new PushNotification(student.Id, PushTrigger.Notice, PushRules.RefKey(PushTrigger.Notice, notice.Id.ToString()), Day, At(9, 5));
                db.Add(notification);
                notifications[body] = notification.Id;
                foreach (var _ in deliveries)
                {
                    await queue.EnqueueAsync(PushRules.Deliver(notification.Id, Guid.NewGuid(), At(19), At(9, 5)), Ct);
                }
            }

            await db.SaveChangesAsync(Ct);
            foreach (var (body, deliveries, _) in cases)
            {
                if (deliveries.Length == 0)
                {
                    continue;
                }

                var prefix = $"{PushRules.DeliverJobType}:{notifications[body]}:";
                var jobs = await db.QueueJobs.Where(j => j.IdempotencyKey!.StartsWith(prefix)).Select(j => j.Id).ToListAsync(Ct);
                for (var i = 0; i < deliveries.Length; i++)
                {
                    // "Discarded" é o trabalho concluído sem id do provedor: a entrega descartada na reconferência (§5).
                    var (status, externalId) = deliveries[i] switch
                    {
                        accepted => ("Succeeded", "projects/sintetico/messages/1"),
                        "Discarded" => ("Succeeded", null),
                        var other => (other, (string?)null),
                    };
                    await db.Database.ExecuteSqlAsync(
                        $"UPDATE \"QueueJobs\" SET \"Status\" = {status}, \"ExternalId\" = {externalId} WHERE \"Id\" = {jobs[i]}", Ct);
                }
            }
        }

        await using var read = NewContext(master);
        var rows = await ListNotices.HandleAsync(read, _clock, master, new Names(), new NoticeDeliveries(read), Ct);

        Assert.Equal(cases.ToDictionary(c => c.Body, c => c.Expected), rows.ToDictionary(r => r.Body!, r => r.State));
    }

    [Theory]
    [InlineData("")]
    [InlineData(RoleNames.Student)]
    public async Task Sem_papel_de_gestao_nao_cancela_nem_lista(string role)
    {
        var (a, _) = await SeedUnitsAsync();
        _clock.Now = At(10);
        await CreateAsync(new FakeUser(RoleNames.Admin, a), null, "Aviso");
        await using var db = NewContext(new FakeUser(RoleNames.Master, null));
        var id = (await db.PushNotices.SingleAsync(Ct)).Id;

        Assert.Equal(NoticeStatus.Forbidden, (await CancelAsync(new FakeUser(role, a), id)).Status);
        Assert.Equal(NoticeStatus.Forbidden, (await CancelAsync(new FakeUser(RoleNames.Admin, null), id)).Status);
        Assert.Empty(await ListNotices.HandleAsync(db, _clock, new FakeUser(role, a), new Names(), new NoticeDeliveries(db), Ct));
        Assert.Null((await db.PushNotices.AsNoTracking().SingleAsync(Ct)).CancelledAt);
    }

    [Fact]
    public async Task Trabalhador_que_grava_primeiro_faz_o_cancelamento_virar_tarde_demais()
    {
        var (a, _) = await SeedUnitsAsync();
        _clock.Now = At(10);
        var admin = new FakeUser(RoleNames.Admin, a);
        await CreateAsync(admin, null, "Corrida");
        await using var db = NewContext(admin);
        var id = (await db.PushNotices.SingleAsync(Ct)).Id;
        // o trabalhador pega o trabalho (Status é token de concorrência) entre a retirada da fila e a gravação
        var stale = new RacingQueue(new JobQueue(db, _clock), () =>
            NewContext(admin).Database.ExecuteSqlRawAsync("UPDATE \"QueueJobs\" SET \"Status\" = 'Processing'", Ct));

        var result = await CancelNotice.HandleAsync(db, stale, admin, _clock, id, Ct);

        Assert.Equal(NoticeStatus.TooLate, result.Status);
        Assert.Null((await NewContext(admin).PushNotices.AsNoTracking().SingleAsync(n => n.Id == id, Ct)).CancelledAt);
    }

    [Fact]
    public async Task Lista_limita_a_50_e_nomeia_conta_removida()
    {
        await SeedUnitsAsync();
        await using var db = NewContext(new FakeUser(RoleNames.Master, null));
        var authorGone = Guid.NewGuid();
        for (var i = 0; i < ListNotices.Limit + 3; i++)
        {
            db.PushNotices.Add(new PushNotice(authorGone, null, $"Aviso {i}", At(8).AddMinutes(i), At(9, 0, 1).AddMinutes(i)));
        }

        await db.SaveChangesAsync(Ct);
        _clock.Now = At(12);

        var rows = await ListNotices.HandleAsync(db, _clock, new FakeUser(RoleNames.Master, null), new Names(withNames: false), new NoticeDeliveries(db), Ct);

        Assert.Equal(ListNotices.Limit, rows.Count);
        Assert.All(rows, r => Assert.Equal("Conta removida", r.Author));
        Assert.Contains(rows, r => r.Unit == "Todas as unidades");
    }

    [Fact]
    public async Task Nome_do_autor_nunca_expoe_o_email()
    {
        await SeedUnitsAsync();
        await using var db = NewContext(new FakeUser(RoleNames.Master, null));
        AppUser[] users =
        [
            new() { Id = Guid.NewGuid(), UserName = "master@exemplo.test", NormalizedUserName = "MASTER@EXEMPLO.TEST", Email = "master@exemplo.test" },
            new() { Id = Guid.NewGuid(), UserName = "ana.admin", NormalizedUserName = "ANA.ADMIN", Email = "ana@exemplo.test" },
        ];
        db.Users.AddRange(users);
        await db.SaveChangesAsync(Ct);

        var names = await new AuthorNames(db).NamesAsync([.. users.Select(u => u.Id)], Ct);

        Assert.Equal(AuthorNames.Hidden, names[users[0].Id]);
        Assert.Equal("ana.admin", names[users[1].Id]);
        Assert.DoesNotContain(names.Values, v => v.Contains('@'));
    }

    private sealed class FakeUser(string role, Guid? unitId) : ICurrentUser
    {
        public bool IsAuthenticated => role != "";

        public Guid? UserId { get; } = Guid.NewGuid();

        public Guid? UnitId => unitId;

        public bool IsInRole(string r) => r == role;
    }

    private sealed class Names(bool withNames = true) : IAuthorNames
    {
        public Task<IReadOnlyDictionary<Guid, string>> NamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(withNames ? userIds.ToDictionary(id => id, _ => "Autor Sintético") : new Dictionary<Guid, string>());
    }

    /// <summary>Fila que roda uma ação logo depois de retirar o trabalho, simulando o trabalhador que grava primeiro.</summary>
    private sealed class RacingQueue(IJobQueue inner, Func<Task<int>> beforeSave) : IJobQueue
    {
        public Task<Guid?> EnqueueAsync(JobRequest request, CancellationToken cancellationToken) => inner.EnqueueAsync(request, cancellationToken);

        public async Task<int> CancelPendingAsync(string type, Guid subjectId, CancellationToken cancellationToken)
        {
            var count = await inner.CancelPendingAsync(type, subjectId, cancellationToken);
            await beforeSave();
            return count;
        }
    }

    private sealed class Clock : IClock
    {
        public DateTimeOffset Now { get; set; }

        public DateTimeOffset UtcNow => Now;
    }

    private sealed record Availability(bool IsEnabled) : IPushAvailability;
}
