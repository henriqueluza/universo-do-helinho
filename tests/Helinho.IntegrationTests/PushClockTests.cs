using Helinho.Application.Abstractions;
using Helinho.Application.Push;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Fakes;
using Helinho.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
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

    [Fact]
    public async Task Lembrete_sai_a_partir_das_17h_so_com_missao_ligado_e_dentro_da_janela()
    {
        await SeedAsync();
        Assert.Equal(0, await TickAsync(At(17))); // sem missão cadastrada
        await SeedAsync(new DailyQuest("Missão sintética", 3, 20, null));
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

    private sealed record Availability(bool IsEnabled) : IPushAvailability;
}
