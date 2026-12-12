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
/// Issue #480 (parte 2 da #454): tratador <c>push.fanout</c> (ADR-0010 §5, §6 e §8). Sem host web: o tratador roda num contexto
/// sem usuário, como no trabalhador, e o teste salva no lugar do processador. Horários de Brasília, UTC−3.
/// </summary>
[Collection(PostgresCollection.Name)]
public class PushFanoutJobTests(PostgresFixture postgres)
{
    private static readonly DateOnly Day = new(2026, 12, 11);
    private readonly string _database = $"fanout_{Guid.NewGuid():N}";
    private readonly Clock _clock = new();
    private bool _enabled = true;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset At(int hour, int day = 0) => PushRules.At(Day.AddDays(day), TimeSpan.FromHours(hour));

    private AppDbContext NewContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = _database }.ConnectionString)
            .Options, new FakeUser("", null)); // sem papel nem unidade: o filtro global esconderia todos os alunos

    /// <summary>Uma passada do tratador em <paramref name="now"/> e a gravação que o processador faria.</summary>
    private async Task<JobResult> RunAsync(JobRequest request, DateTimeOffset createdAt, DateTimeOffset now)
    {
        _clock.Now = now;
        await using var db = NewContext();
        using var payload = JsonDocument.Parse(request.Payload.ToJson());
        var job = new JobContext(Guid.NewGuid(), request.Type, request.SubjectId, payload.RootElement, 1, createdAt, createdAt + request.ExpiresIn);
        var result = await new PushFanoutJob(db, new JobQueue(db, _clock), new Availability(_enabled), _clock).HandleAsync(job, Ct);
        await db.SaveChangesAsync(Ct);
        return result;
    }

    private async Task<List<(Guid Student, PushTrigger Trigger)>> SentAsync()
    {
        await using var db = NewContext();
        return [.. (await db.PushNotifications.Select(n => new { n.StudentId, n.Trigger }).ToListAsync(Ct)).Select(n => (n.StudentId, n.Trigger))];
    }

    [Fact]
    public async Task Evento_novo_vai_a_cada_aparelho_dos_aprovados_com_token_sem_repetir_no_reprocessamento()
    {
        var (_, a, b, ev) = await SeedAsync();
        var request = PushRules.Fanout(PushTrigger.EventNew, ev.ToString(), ev, At(12, day: 3), At(10));

        Assert.IsType<JobResult.Succeeded>(await RunAsync(request, At(10), At(10)));
        Assert.IsType<JobResult.Succeeded>(await RunAsync(request, At(10), At(11))); // reprocessado: ninguém recebe duas vezes

        Assert.Equal(new[] { a, b }.Order(), (await SentAsync()).Select(n => n.Student).Order());
        await using var db = NewContext();
        var delivers = await db.QueueJobs.Where(j => j.Type == PushRules.DeliverJobType).ToListAsync(Ct);
        Assert.Equal(3, delivers.Count); // b tem dois aparelhos; sem aprovação ou sem token, ninguém
        Assert.All(delivers, d => Assert.Equal(["notificationId", "v"], JsonDocument.Parse(d.Payload).RootElement.EnumerateObject().Select(p => p.Name).Order()));
        Assert.All(delivers, d => Assert.Equal($"push.deliver:{JsonDocument.Parse(d.Payload).RootElement.GetProperty("notificationId")}:{d.SubjectId}", d.IdempotencyKey));
    }

    [Fact]
    public async Task Sem_vaga_evento_novo_e_adiado_uma_vez_e_os_demais_sao_descartados()
    {
        var (_, a, b, ev) = await SeedAsync();
        Assert.IsType<JobResult.Succeeded>(await RunAsync(PushRules.Fanout(PushTrigger.Badge, BadgeCatalog.Nivel10, a, At(19), At(9)), At(9), At(9)));
        var ending = PushRules.Fanout(PushTrigger.EventEnding, ev.ToString(), ev, At(12, day: 3), At(10));
        Assert.IsType<JobResult.Succeeded>(await RunAsync(ending, At(10), At(10))); // a já usou a vaga do dia: descartado

        var eventNew = PushRules.Fanout(PushTrigger.EventNew, ev.ToString(), ev, At(12, day: 3), At(11));
        var deferred = Assert.IsType<JobResult.Retry>(await RunAsync(eventNew, At(11), At(11)));
        Assert.Equal((PushFanoutJob.NoSlot, (DateTimeOffset?)At(9, day: 1)), (deferred.ErrorCode, deferred.NotBefore));
        Assert.IsType<JobResult.Succeeded>(await RunAsync(PushRules.Fanout(PushTrigger.Badge, BadgeCatalog.CemPerguntas, a, At(19, day: 1), At(9, day: 1)), At(9, day: 1), At(9, day: 1)));
        Assert.IsType<JobResult.Succeeded>(await RunAsync(eventNew, At(11), At(9, day: 1))); // adiado só uma vez: b recebe, a fica sem

        Assert.Equal(
            [(a, PushTrigger.Badge), (a, PushTrigger.Badge), (b, PushTrigger.EventNew), (b, PushTrigger.EventEnding)],
            (await SentAsync()).OrderBy(n => n.Student == a ? 0 : 1).ThenBy(n => n.Trigger).ToList());
    }

    [Theory]
    [InlineData(19, 0)]
    [InlineData(8, 1)]
    public async Task Fora_da_janela_evento_novo_espera_as_9h_e_conquista_e_descartada(int hour, int day)
    {
        var (_, a, _, ev) = await SeedAsync();

        var waiting = await RunAsync(PushRules.Fanout(PushTrigger.EventNew, ev.ToString(), ev, At(12, day: 3), At(hour, day)), At(hour, day), At(hour, day));
        var badge = await RunAsync(PushRules.Fanout(PushTrigger.Badge, BadgeCatalog.Nivel10, a, At(19, day), At(9, day)), At(9, day), At(hour, day));

        var retry = Assert.IsType<JobResult.Retry>(waiting);
        Assert.Equal((PushFanoutJob.OutsideWindow, (DateTimeOffset?)At(9, day: 1)), (retry.ErrorCode, retry.NotBefore));
        Assert.IsType<JobResult.Succeeded>(badge);
        Assert.Empty(await SentAsync());
    }

    [Fact]
    public async Task Evento_terminando_e_lembrete_vao_so_para_quem_nao_jogou()
    {
        var (_, a, b, ev) = await SeedAsync();
        await using (var db = NewContext())
        {
            var question = new Question(QuizType.Cultural, AgeBand.Age8To10, "Pergunta sintética?", "Explicação sintética.",
                [("Um", true), ("Dois", false), ("Três", false), ("Quatro", false)]);
            var session = new QuizSession(a, QuizType.Cultural, 5, At(10));
            db.AddRange(question, session, new QuizAnswer(session.Id, question.Id, "a", true, 10, At(10)),
                new DailyQuest("Missão sintética", 3, 20, null));
            await db.SaveChangesAsync(Ct);
        }

        await RunAsync(PushRules.Fanout(PushTrigger.EventEnding, ev.ToString(), ev, At(12, day: 3), At(11)), At(11), At(11));
        await RunAsync(PushRules.Fanout(PushTrigger.DailyQuests, "2026-12-12", null, At(19, day: 1), At(17, day: 1)), At(17, day: 1), At(17, day: 1));

        Assert.Equal([(b, PushTrigger.EventEnding), (a, PushTrigger.DailyQuests), (b, PushTrigger.DailyQuests)],
            (await SentAsync()).OrderBy(n => n.Trigger).ThenBy(n => n.Student == a ? 0 : 1).ToList());
    }

    [Fact]
    public async Task Aviso_vai_so_para_a_unidade_fora_do_limite_e_marca_o_envio()
    {
        var (unit, a, _, ev) = await SeedAsync();
        var notice = new PushNotice(Guid.NewGuid(), unit, "Recado sintético", At(9), At(10));
        await using (var db = NewContext())
        {
            db.PushNotices.Add(notice);
            await db.SaveChangesAsync(Ct);
        }

        await RunAsync(PushRules.Fanout(PushTrigger.EventNew, ev.ToString(), ev, At(12, day: 3), At(9)), At(9), At(9));
        await RunAsync(PushRules.Fanout(PushTrigger.Notice, notice.Id.ToString(), notice.Id, At(10, day: 1), At(10)), At(10), At(10));

        Assert.Equal(2, (await SentAsync()).Count(n => n.Student == a)); // evento e aviso no mesmo dia
        Assert.Equal((a, PushTrigger.Notice), Assert.Single(await SentAsync(), n => n.Trigger == PushTrigger.Notice));
        await using var check = NewContext();
        var sent = await check.PushNotices.IgnoreQueryFilters().SingleAsync(Ct);
        Assert.Equal(((DateTimeOffset?)At(10), (int?)1), (sent.SentAt, sent.RecipientCount));
    }

    [Fact]
    public async Task Com_o_push_desligado_nada_e_enfileirado()
    {
        var (_, _, _, ev) = await SeedAsync();
        _enabled = false;

        var result = await RunAsync(PushRules.Fanout(PushTrigger.EventNew, ev.ToString(), ev, At(12, day: 3), At(10)), At(10), At(10));

        Assert.Equal(PushFanoutJob.PushOff, Assert.IsType<JobResult.Fail>(result).ErrorCode);
        await using var db = NewContext();
        Assert.Equal((0, 0), (await db.PushNotifications.CountAsync(Ct), await db.QueueJobs.CountAsync(Ct)));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"v\":1,\"trigger\":\"desconhecido\",\"ref\":\"00000000-0000-0000-0000-000000000001\"}")]
    [InlineData("{\"v\":1,\"trigger\":\"event-new\",\"ref\":\"nao-e-guid\"}")]
    [InlineData("{\"v\":1,\"trigger\":\"event-new\",\"ref\":7}")]
    [InlineData("{\"v\":1,\"trigger\":\"daily-quests\",\"ref\":\"11/12/2026\"}")]
    public async Task Payload_fora_do_formato_falha_sem_gravar_nada(string json)
    {
        await SeedAsync();
        _clock.Now = At(10);
        await using var db = NewContext();
        using var payload = JsonDocument.Parse(json);
        var job = new JobContext(Guid.NewGuid(), PushRules.FanoutJobType, null, payload.RootElement, 1, At(10), At(12, day: 3));

        var result = await new PushFanoutJob(db, new JobQueue(db, _clock), new Availability(true), _clock).HandleAsync(job, Ct);
        await db.SaveChangesAsync(Ct);

        Assert.Equal(PushFanoutJob.PayloadInvalid, Assert.IsType<JobResult.Fail>(result).ErrorCode);
        Assert.Equal((0, 0), (await db.PushNotifications.CountAsync(Ct), await db.QueueJobs.CountAsync(Ct)));
    }

    [Fact]
    public async Task Aviso_fora_da_janela_espera_as_9h_sem_marcar_o_envio()
    {
        var (unit, _, _, _) = await SeedAsync();
        var notice = await AddNoticeAsync(unit, sendAt: At(19));

        var result = await RunAsync(PushRules.Fanout(PushTrigger.Notice, notice.ToString(), notice, At(19, day: 1), At(19)), At(19), At(19));

        var retry = Assert.IsType<JobResult.Retry>(result);
        Assert.Equal((PushFanoutJob.OutsideWindow, (DateTimeOffset?)At(9, day: 1)), (retry.ErrorCode, retry.NotBefore));
        Assert.Empty(await SentAsync());
        await using var db = NewContext();
        Assert.Null((await db.PushNotices.IgnoreQueryFilters().SingleAsync(Ct)).SentAt);
    }

    [Fact]
    public async Task Aviso_reprocessado_mantem_o_envio_e_a_contagem_da_primeira_passada()
    {
        var (unit, _, _, _) = await SeedAsync();
        var notice = await AddNoticeAsync(unit, sendAt: At(10));
        var request = PushRules.Fanout(PushTrigger.Notice, notice.ToString(), notice, At(10, day: 1), At(10));

        await RunAsync(request, At(10), At(10));
        await RunAsync(request, At(10), At(11)); // posse expirou: a RefKey já existe e ninguém é novo

        await using var db = NewContext();
        var sent = await db.PushNotices.IgnoreQueryFilters().SingleAsync(Ct);
        Assert.Equal(((DateTimeOffset?)At(10), (int?)1), (sent.SentAt, sent.RecipientCount));
        Assert.Single(await SentAsync());
    }

    [Fact]
    public async Task Aviso_que_ainda_nao_chegou_na_hora_nao_sai()
    {
        var (unit, _, _, _) = await SeedAsync();
        var notice = await AddNoticeAsync(unit, sendAt: At(15));

        var result = await RunAsync(PushRules.Fanout(PushTrigger.Notice, notice.ToString(), notice, At(15, day: 1), At(10)), At(10), At(10));

        Assert.IsType<JobResult.Succeeded>(result);
        Assert.Empty(await SentAsync());
    }

    [Fact]
    public async Task Condicao_que_nao_vale_mais_termina_sem_envio()
    {
        var (unit, _, _, ev) = await SeedAsync();
        var cancelled = await AddNoticeAsync(unit, sendAt: At(10), cancel: true);

        var results = new[]
        {
            await RunAsync(PushRules.Fanout(PushTrigger.Notice, cancelled.ToString(), cancelled, At(10, day: 1), At(10)), At(10), At(10)),
            await RunAsync(PushRules.Fanout(PushTrigger.EventNew, ev.ToString(), ev, At(12, day: 3), At(10)), At(10), At(12, day: 3)), // evento encerrado
            await RunAsync(PushRules.Fanout(PushTrigger.DailyQuests, "2026-12-12", null, At(19, day: 1), At(17, day: 1)), At(17, day: 1), At(17, day: 1)), // sem missão
            await RunAsync(PushRules.Fanout(PushTrigger.DailyQuests, "2026-12-11", null, At(19), At(17)), At(17), At(17, day: 1)), // outro dia
        };

        Assert.All(results, r => Assert.IsType<JobResult.Succeeded>(r));
        Assert.Empty(await SentAsync());
    }

    [Fact]
    public async Task Evento_criado_a_noite_espera_as_9h_e_sem_vaga_adia_mais_uma_vez()
    {
        var (_, a, b, ev) = await SeedAsync();
        var request = PushRules.Fanout(PushTrigger.EventNew, ev.ToString(), ev, At(12, day: 3), At(20));
        Assert.Equal(PushFanoutJob.OutsideWindow, Assert.IsType<JobResult.Retry>(await RunAsync(request, At(20), At(20))).ErrorCode);
        Assert.IsType<JobResult.Succeeded>(await RunAsync(PushRules.Fanout(PushTrigger.Badge, BadgeCatalog.Nivel10, a, At(19, day: 1), At(9, day: 1)), At(9, day: 1), At(9, day: 1)));

        var second = Assert.IsType<JobResult.Retry>(await RunAsync(request, At(20), At(9, day: 1))); // a ficou sem vaga: segunda e última espera
        Assert.Equal((PushFanoutJob.NoSlot, (DateTimeOffset?)At(9, day: 2)), (second.ErrorCode, second.NotBefore));
        Assert.IsType<JobResult.Succeeded>(await RunAsync(request, At(20), At(9, day: 2)));

        Assert.Contains((b, PushTrigger.EventNew), await SentAsync());
    }

    [Fact]
    public void O_tratador_segue_a_politica_do_adr()
    {
        var policy = PushFanoutJob.FanoutPolicy;

        Assert.Equal((3, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(10), 1, TimeSpan.FromSeconds(60), TimeSpan.FromMinutes(2)),
            (policy.MaxAttempts, policy.MinBackoff, policy.MaxBackoff, policy.BatchSize, policy.ItemTimeout, policy.Lease));
    }

    private async Task<Guid> AddNoticeAsync(Guid unit, DateTimeOffset sendAt, bool cancel = false)
    {
        var notice = new PushNotice(Guid.NewGuid(), unit, "Recado sintético", At(8), sendAt);
        await using var db = NewContext();
        db.PushNotices.Add(notice);
        await db.SaveChangesAsync(Ct);
        if (cancel)
        {
            await db.PushNotices.IgnoreQueryFilters().Where(n => n.Id == notice.Id).ExecuteUpdateAsync(u => u.SetProperty(n => n.CancelledAt, At(9)), Ct);
        }

        return notice.Id;
    }

    /// <summary>
    /// Unidade com o aluno <c>a</c> (aprovado, um aparelho), sem aprovação e sem token; outra unidade com <c>b</c> (aprovado,
    /// dois aparelhos); e um evento Cultural criado às 8h do dia, ativo por três dias.
    /// </summary>
    private async Task<(Guid Unit, Guid A, Guid B, Guid Event)> SeedAsync()
    {
        await using var db = NewContext();
        await db.Database.MigrateAsync(Ct);
        var (unit, other) = (new Unit("Unidade Sintética"), new Unit("Outra Unidade Sintética"));
        db.AddRange(unit, other);
        Student Add(Unit at, bool approved, int tokens)
        {
            var user = new AppUser { UserName = $"aluno-{Guid.NewGuid():N}", UnitId = at.Id };
            db.Add(user); // o Identity gera o id ao rastrear
            var student = new Student(user.Id, at.Id, $"P-{Guid.NewGuid():N}"[..8], "Aluno Fictício", "Rua Sintética, 1",
                new DateOnly(2016, 1, 1), "Responsável Fictício", "5A", Day);
            if (approved)
            {
                student.ApproveByGuardian();
            }

            db.Add(student);
            db.PushTokens.AddRange(Enumerable.Range(0, tokens).Select(i => new PushToken(user.Id, $"token-sintetico-{Guid.NewGuid():N}", "android", At(8))));
            return student;
        }

        var (a, b) = (Add(unit, approved: true, tokens: 1), Add(other, approved: true, tokens: 2));
        Add(unit, approved: false, tokens: 1);
        Add(unit, approved: true, tokens: 0);
        var ev = new LiveEvent("Festival Sintético", "", QuizType.Cultural, At(12, day: 3), At(8));
        db.LiveEvents.Add(ev);
        await db.SaveChangesAsync(Ct);
        return (unit.Id, a.Id, b.Id, ev.Id);
    }

    private sealed class Clock : TimeProvider, IClock
    {
        public DateTimeOffset Now { get; set; }

        public DateTimeOffset UtcNow => Now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed record Availability(bool IsEnabled) : IPushAvailability;
}
