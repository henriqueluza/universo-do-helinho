using System.Text.Json;
using Helinho.Application.Abstractions;
using Helinho.Application.LiveEvents;
using Helinho.Application.Push;
using Helinho.Application.Quizzes;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Helinho.Infrastructure.Seeding;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Helinho.IntegrationTests;

/// <summary>
/// Issues #456 e #491: gatilhos do ADR-0010 §5 enfileirados na gravação da regra de negócio. Sem host web, com banco próprio por
/// teste. Horários de Brasília, UTC−3.
/// </summary>
[Collection(PostgresCollection.Name)]
public class PushTriggersTests(PostgresFixture postgres)
{
    private readonly string _database = $"gatilhos_{Guid.NewGuid():N}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset At(int hour) => PushRules.At(new DateOnly(2026, 12, 11), TimeSpan.FromHours(hour));

    private AppDbContext NewContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = _database }.ConnectionString)
            .Options, new FakeUser("", null));

    private static PushTriggers Triggers(AppDbContext db, DateTimeOffset now, bool enabled = true) =>
        new(new JobQueue(db, new FixedClock(now)), new Availability(enabled));

    private static Task<Guid> CreateEventAsync(AppDbContext db, DateTimeOffset now, bool enabled = true, string title = "Festival Sintético") =>
        CreateLiveEvent.HandleAsync(db, new FixedClock(now), Triggers(db, now, enabled), title, "", QuizType.Cultural, now.AddDays(3), Ct);

    /// <summary>Primeira resposta em cultural: desbloqueia <c>visitou-o-atelie</c>.</summary>
    private static Task UnlockAsync(AppDbContext db, Guid student, DateTimeOffset now, bool enabled = true) =>
        BadgeRules.UnlockAsync(db, Triggers(db, now, enabled), new BadgeContext(student, QuizType.Cultural, true, false, false, 10, now), Ct);

    private async Task<List<QueueJob>> JobsAsync()
    {
        await using var db = NewContext();
        return await db.QueueJobs.AsNoTracking().ToListAsync(Ct);
    }

    [Fact]
    public async Task Evento_novo_grava_um_push_fanout_junto_com_o_evento_e_o_CreatedAt_do_relogio()
    {
        await SeedAsync();
        await using var db = NewContext();

        var id = await CreateEventAsync(db, At(10));

        var job = Assert.Single(await JobsAsync());
        Assert.Equal((PushRules.FanoutJobType, (Guid?)id, $"push.fanout:event-new:{id}", At(10).AddDays(3)), (job.Type, job.SubjectId, job.IdempotencyKey, job.ExpiresAt));
        var payload = JsonDocument.Parse(job.Payload).RootElement;
        Assert.Equal(("event_new", id.ToString()), (payload.GetProperty("trigger").GetString(), payload.GetProperty("ref").GetString()));
        await using var check = NewContext();
        Assert.Equal(At(10), (await check.LiveEvents.SingleAsync(Ct)).CreatedAt);
    }

    [Fact]
    public async Task Falha_na_gravacao_do_evento_nao_deixa_trabalho_orfao()
    {
        await SeedAsync();
        await using var db = NewContext();
        await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "LiveEvents" ADD CONSTRAINT falha_simulada CHECK ("Title" <> 'Recusado')""", Ct);

        await Assert.ThrowsAsync<DbUpdateException>(() => CreateEventAsync(db, At(10), title: "Recusado"));

        Assert.Empty(await JobsAsync());
    }

    [Fact]
    public async Task Com_push_desligado_o_evento_e_gravado_sem_trabalho()
    {
        await SeedAsync();
        await using var db = NewContext();

        await CreateEventAsync(db, At(10), enabled: false);

        Assert.Empty(await JobsAsync());
        await using var check = NewContext();
        Assert.Equal(1, await check.LiveEvents.CountAsync(Ct));
    }

    [Fact]
    public async Task Conquista_grava_um_push_fanout_com_a_chave_do_aluno_e_o_mesmo_desbloqueio_nao_gera_dois()
    {
        var student = await SeedAsync();

        for (var i = 0; i < 2; i++) // a segunda resposta encontra a conquista já gravada
        {
            await using var db = NewContext();
            await UnlockAsync(db, student, At(10 + i));
            await db.SaveChangesAsync(Ct);
        }

        var job = Assert.Single(await JobsAsync());
        Assert.Equal(
            (PushRules.FanoutJobType, (Guid?)student, $"push.fanout:badge:{BadgeCatalog.VisitouOAtelie}:{student}", At(19)),
            (job.Type, job.SubjectId, job.IdempotencyKey, job.ExpiresAt));
        Assert.Equal(BadgeCatalog.VisitouOAtelie, JsonDocument.Parse(job.Payload).RootElement.GetProperty("ref").GetString());
    }

    [Theory]
    [InlineData(false, 10)] // Push__Provider=Off
    [InlineData(true, 19)] // fora da janela: o tratador descartaria
    [InlineData(true, 8)]
    public async Task Conquista_sem_push_ligado_ou_fora_da_janela_e_gravada_sem_trabalho(bool enabled, int hour)
    {
        var student = await SeedAsync();
        await using var db = NewContext();

        await UnlockAsync(db, student, At(hour), enabled);
        await db.SaveChangesAsync(Ct);

        Assert.Empty(await JobsAsync());
        await using var check = NewContext();
        Assert.Equal(1, await check.StudentBadges.CountAsync(Ct));
    }

    /// <summary>Esquema migrado, catálogo de conquistas e um aluno sintético; devolve o id do aluno.</summary>
    private async Task<Guid> SeedAsync()
    {
        await using var db = NewContext();
        await db.Database.MigrateAsync(Ct);
        await BadgeCatalogSeeder.EnsureAsync(db, Ct);
        var unit = new Unit("Unidade Sintética");
        var user = new AppUser { UserName = $"aluno-{Guid.NewGuid():N}", UnitId = unit.Id };
        db.AddRange(unit, user);
        var student = new Student(user.Id, unit.Id, "P-0491", "Aluno Fictício", "Rua Sintética, 1",
            new DateOnly(2016, 1, 1), "Responsável Fictício", "5A", new DateOnly(2026, 12, 1));
        db.Add(student);
        await db.SaveChangesAsync(Ct);
        return student.Id;
    }

    private sealed record Availability(bool IsEnabled) : IPushAvailability;
}
