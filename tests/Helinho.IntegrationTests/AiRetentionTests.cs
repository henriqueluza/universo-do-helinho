using Helinho.Application.Ai;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Fakes;
using Helinho.Infrastructure.Persistence;
using Helinho.Application.Abstractions;
using Helinho.Web.Composition;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Helinho.IntegrationTests;

/// <summary>Issue #337: retenção de 30 dias do texto descartado e do assunto (ADR-0004 D7, pendência IA-2). Sem host web.</summary>
[Collection(PostgresCollection.Name)]
public class AiRetentionTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid User = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly string _database = $"ret_{Guid.NewGuid():N}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private AppDbContext NewContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = _database }.ConnectionString)
            .Options, new AnonymousCurrentUser());

    private static AiGenerationJob Job(int daysAgo, string? subject) =>
        new(AiJobKind.Batch, QuizType.Conhecimento, AgeBand.Age8To10, 5, subject, User, Now.AddDays(-daysAgo));

    private static AiQuestionSuggestion Suggestion(Guid jobId, int position) =>
        new(jobId, position, "Enunciado?", ["A", "B", "C", "D"], 1, "Explicação.");

    [Fact]
    public async Task Apaga_texto_descartado_e_assunto_com_mais_de_30_dias_e_preserva_o_resto()
    {
        await using var db = NewContext();
        await db.Database.MigrateAsync(Ct);
        var oldJob = Job(40, "dinossauros");
        var newJob = Job(5, "planetas");
        db.AiGenerationJobs.AddRange(oldJob, newJob);

        var oldDiscarded = Suggestion(oldJob.Id, 0);
        oldDiscarded.Discard(User, Now.AddDays(-31));
        var recentDiscarded = Suggestion(oldJob.Id, 1);
        recentDiscarded.Discard(User, Now.AddDays(-29));
        var oldPending = Suggestion(oldJob.Id, 2);
        db.AiQuestionSuggestions.AddRange(oldDiscarded, recentDiscarded, oldPending);
        await db.SaveChangesAsync(Ct);

        var first = await AiRetention.PurgeAsync(db, Now, Ct);
        var second = await AiRetention.PurgeAsync(db, Now, Ct); // idempotente
        await using var read = NewContext();

        Assert.Equal(new AiRetentionResult(1, 1), first);
        Assert.Equal(new AiRetentionResult(0, 0), second);
        var purged = await read.AiQuestionSuggestions.AsNoTracking().SingleAsync(s => s.Id == oldDiscarded.Id, Ct);
        Assert.Equal(("", "", "", AiSuggestionStatus.Discarded, User, Now), (purged.Statement, purged.OptionA, purged.Explanation, purged.Status, purged.DecidedByUserId, purged.ContentPurgedAt));
        Assert.Equal(Now.AddDays(-31), purged.DecidedAt); // quem, quando e a decisão ficam
        Assert.Equal("Enunciado?", (await read.AiQuestionSuggestions.AsNoTracking().SingleAsync(s => s.Id == recentDiscarded.Id, Ct)).Statement);
        var pending = await read.AiQuestionSuggestions.AsNoTracking().SingleAsync(s => s.Id == oldPending.Id, Ct);
        Assert.Equal(("Enunciado?", null), (pending.Statement, pending.ContentPurgedAt)); // pendente nunca é apagada
        Assert.Null((await read.AiGenerationJobs.AsNoTracking().SingleAsync(j => j.Id == oldJob.Id, Ct)).Subject);
        Assert.Equal("planetas", (await read.AiGenerationJobs.AsNoTracking().SingleAsync(j => j.Id == newJob.Id, Ct)).Subject);
    }

    private sealed class NoopProcessor : IJobProcessor
    {
        public Task<JobBatchResult> ProcessBatchAsync(JobLane lane, CancellationToken stopping, CancellationToken abort) => Task.FromResult(new JobBatchResult(0, null));

        public Task<int> PurgeFinishedAsync(TimeSpan retention, int batchSize, CancellationToken cancellationToken) => Task.FromResult(0);
    }

    [Fact]
    public async Task Laco_de_limpeza_do_trabalhador_roda_a_purga_da_IA_sem_nenhum_tratador_de_IA_registrado()
    {
        await using (var seed = NewContext())
        {
            await seed.Database.MigrateAsync(Ct);
            var job = Job(40, "dinossauros");
            seed.AiGenerationJobs.Add(job);
            var discarded = Suggestion(job.Id, 0);
            discarded.Discard(User, Now.AddDays(-31));
            seed.AiQuestionSuggestions.Add(discarded);
            await seed.SaveChangesAsync(Ct);
        }

        var services = new ServiceCollection();
        services.AddScoped<IAppDbContext>(_ => NewContext()); // só o banco: a IA (tratadores, chave) não existe aqui
        using var worker = new JobWorker(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), new NoopProcessor(),
            Options.Create(new FilaOptions()), new ManualTime(Now), NullLogger<JobWorker>.Instance);

        await worker.StartAsync(Ct);
        try
        {
            await using var read = NewContext();
            for (var i = 0; i < 100 && await read.AiGenerationJobs.AsNoTracking().AnyAsync(j => j.Subject != null, Ct); i++)
            {
                await Task.Delay(100, Ct);
            }

            Assert.False(await read.AiGenerationJobs.AsNoTracking().AnyAsync(j => j.Subject != null, Ct));
            Assert.Equal("", (await read.AiQuestionSuggestions.AsNoTracking().SingleAsync(Ct)).Statement);
        }
        finally
        {
            await worker.StopAsync(Ct);
        }
    }
}
