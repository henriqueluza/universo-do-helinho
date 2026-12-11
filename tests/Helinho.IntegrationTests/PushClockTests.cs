using Helinho.Application.Abstractions;
using Helinho.Application.Push;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Fakes;
using Helinho.Infrastructure.Persistence;
using Helinho.Web.Composition;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Helinho.IntegrationTests;

/// <summary>Issue #457: relógio do push (ADR-0010 §8.3) com relógio manual e Postgres, sem host web. Horários de Brasília, UTC−3.</summary>
[Collection(PostgresCollection.Name)]
public sealed class PushClockTests(PostgresFixture postgres)
{
    private static readonly DateOnly Day = new(2026, 12, 11);
    private readonly string _database = $"clock_{Guid.NewGuid():N}";
    private readonly ManualTime _time = new(At(8));
    private bool _enabled = true;
    private int _raced;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset At(int hour, int minute = 0, int day = 0) => PushRules.At(Day.AddDays(day), new TimeSpan(hour, minute, 0));

    private AppDbContext NewContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = _database }.ConnectionString)
            .Options, new FakeUser("", null));

    private async Task<int> TickAsync(DateTimeOffset now)
    {
        _time.Advance(now - _time.GetUtcNow());
        await using var db = NewContext();
        return await new PushClock(db, new JobQueue(db, new SystemClock(_time)), new Availability(_enabled), _time).TickAsync(Ct);
    }

    private async Task<List<(string? Key, DateTimeOffset ExpiresAt)>> FanoutsAsync()
    {
        await using var db = NewContext();
        return [.. (await db.QueueJobs.Where(j => j.Type == PushRules.FanoutJobType).OrderBy(j => j.CreatedAt).ToListAsync(Ct))
            .Select(j => (j.IdempotencyKey, j.ExpiresAt))];
    }

    private async Task SeedAsync(params object[] entities)
    {
        await using var db = NewContext();
        await db.Database.MigrateAsync(Ct);
        db.AddRange(entities);
        await db.SaveChangesAsync(Ct);
    }

    private static DailyQuest Quest() => new("Missão sintética", 3, 20, null);

    [Fact]
    public async Task Lembrete_sai_a_partir_das_17h_so_com_missao_ligado_e_dentro_da_janela()
    {
        await SeedAsync();
        Assert.Equal(0, await TickAsync(At(17))); // sem missão cadastrada
        await SeedAsync(Quest());
        _enabled = false;
        Assert.Equal(0, await TickAsync(At(17, 30))); // push desligado
        _enabled = true;

        Assert.Equal(0, await TickAsync(At(16, 59, day: 1)));
        Assert.Equal(1, await TickAsync(At(17, day: 1)));
        Assert.Equal(0, await TickAsync(At(17, 1, day: 1))); // a volta seguinte pula a chave
        Assert.Equal(0, await TickAsync(At(19, day: 2))); // fora da janela, o lembrete do dia não nasce

        Assert.Equal([("push.fanout:daily-quests:2026-12-12", At(19, day: 1))], await FanoutsAsync());
    }

    [Fact]
    public async Task Evento_terminando_so_para_evento_longo_quando_faltam_24h()
    {
        var longEvent = new LiveEvent("Festival Sintético", "", QuizType.Cultural, At(12, day: 3), At(8));
        var shortEvent = new LiveEvent("Rodada Sintética", "", QuizType.Ambiental, At(9, day: 3), At(10, day: 2)); // 23 h
        await SeedAsync(longEvent, shortEvent);

        Assert.Equal(0, await TickAsync(At(11, 59, day: 2))); // faltam 24 h e 1 min
        Assert.Equal(1, await TickAsync(At(12, day: 2)));
        Assert.Equal(0, await TickAsync(At(12, 1, day: 2)));
        Assert.Equal(0, await TickAsync(At(18, day: 2))); // o curto nunca entra, nem com menos de 24 h para o fim

        Assert.Equal([($"push.fanout:event-ending:{longEvent.Id}", At(12, day: 3))], await FanoutsAsync());
    }

    [Fact]
    public async Task Trabalhador_ignora_a_chave_gravada_por_outra_replica_sem_log_e_para_antes_do_descarte()
    {
        await SeedAsync(Quest());
        _time.Advance(At(17) - _time.GetUtcNow());
        var services = new ServiceCollection()
            .AddScoped(_ => NewContext()).AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>())
            .AddScoped<IJobQueue>(sp => new RacingQueue(new JobQueue(sp.GetRequiredService<AppDbContext>(), new SystemClock(_time)), OtherReplicaAsync))
            .AddSingleton<IPushAvailability>(new Availability(true)).AddSingleton<TimeProvider>(_time).AddScoped<PushClock>();
        await using var provider = services.BuildServiceProvider();
        var log = new Warnings();
        using var worker = new JobWorker(provider.GetRequiredService<IServiceScopeFactory>(), new IdleProcessor(), Options.Create(new FilaOptions()), _time, log);

        await worker.StartAsync(Ct);
        await _time.TimerCreated.WaitAsync(Ct); // a limpeza
        await _time.TimerCreated.WaitAsync(Ct); // o relógio, depois de perder a corrida e repetir a volta
        _time.Advance(PushClock.Interval);
        await _time.TimerCreated.WaitAsync(Ct); // a volta seguinte
        await worker.StopAsync(Ct);

        Assert.Equal(1, _raced);
        Assert.Equal(["push.fanout:daily-quests:2026-12-11"], (await FanoutsAsync()).Select(f => f.Key));
        Assert.Equal(0, log.Count);
    }

    /// <summary>A outra réplica grava a mesma chave entre a conferência e a gravação desta, uma vez.</summary>
    private async Task OtherReplicaAsync(JobRequest request)
    {
        if (Interlocked.Exchange(ref _raced, 1) == 0)
        {
            await using var db = NewContext();
            await new JobQueue(db, new SystemClock(_time)).EnqueueAsync(request, Ct);
            await db.SaveChangesAsync(Ct);
        }
    }

    private sealed class RacingQueue(IJobQueue inner, Func<JobRequest, Task> otherReplica) : IJobQueue
    {
        public async Task<Guid?> EnqueueAsync(JobRequest request, CancellationToken cancellationToken)
        {
            var id = await inner.EnqueueAsync(request, cancellationToken);
            await otherReplica(request);
            return id;
        }

        public Task<int> CancelPendingAsync(string type, Guid subjectId, CancellationToken cancellationToken) =>
            inner.CancelPendingAsync(type, subjectId, cancellationToken);
    }

    private sealed class IdleProcessor : IJobProcessor
    {
        public Task<JobBatchResult> ProcessBatchAsync(JobLane lane, CancellationToken stopping, CancellationToken abort) => Task.FromResult(new JobBatchResult(0, null));

        public Task<int> PurgeFinishedAsync(TimeSpan retention, int batchSize, CancellationToken cancellationToken) => Task.FromResult(0);
    }

    private sealed class Warnings : ILogger<JobWorker>
    {
        public int Count { get; private set; }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Count += logLevel >= LogLevel.Warning ? 1 : 0;
    }

    private sealed record Availability(bool IsEnabled) : IPushAvailability;
}
