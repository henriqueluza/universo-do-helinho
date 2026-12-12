using System.Text.Json;
using Helinho.Application.Abstractions;
using Helinho.Application.Push;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Helinho.IntegrationTests;

/// <summary>
/// Issue #490 (parte 2 da #455): tratador <c>push.deliver</c> (ADR-0010 §4.2, §8.2 e §10). Sem host web: contexto sem usuário,
/// como no trabalhador, e o teste salva no lugar do processador. Horários de Brasília, UTC−3.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class PushDeliverJobTests(PostgresFixture postgres) : IDisposable
{
    private static readonly DateOnly Day = new(2026, 12, 11);
    private readonly string _database = $"deliver_{Guid.NewGuid():N}";
    private readonly LogCapturado _logs = new();
    private readonly Sender _sender = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _logs.Dispose();

    private static DateTimeOffset At(int hour, int day = 0) => PushRules.At(Day.AddDays(day), TimeSpan.FromHours(hour));

    private AppDbContext NewContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = _database }.ConnectionString)
            .Options, new FakeUser("", null)); // sem papel nem unidade: o filtro global esconderia o aluno

    /// <summary>Uma passada do tratador em <paramref name="now"/> e a gravação que o processador faria.</summary>
    private async Task<JobResult> RunAsync(JobRequest request, DateTimeOffset now)
    {
        await using var db = NewContext();
        using var payload = JsonDocument.Parse(request.Payload.ToJson());
        var job = new JobContext(Guid.NewGuid(), request.Type, request.SubjectId, payload.RootElement, 2, now, now + request.ExpiresIn);
        var logger = new Logger<PushDeliverJob>(new LoggerFactory([_logs]));
        var result = await new PushDeliverJob(db, _sender, new Clock(now), logger).HandleAsync(job, Ct);
        await db.SaveChangesAsync(Ct);
        return result;
    }

    [Fact]
    public async Task Sent_monta_a_mensagem_da_P24_e_loga_so_id_tipo_tentativa_classe_e_codigo()
    {
        var seed = await SeedAsync();

        var result = await RunAsync(PushRules.Deliver(seed.EventNotification, seed.Token, At(12, day: 3), At(10)), At(10));

        Assert.Equal("projects/p/messages/1", Assert.IsType<JobResult.Succeeded>(result).ExternalId);
        var message = Assert.Single(_sender.Messages);
        Assert.Equal((seed.TokenValue, "android", "Evento novo no Universo do Helinho!", "event_new", At(10, day: 1)),
            (message.DeviceToken, message.Platform, message.Title, message.CollapseKey, message.ExpiresAt));
        Assert.Equal(new Dictionary<string, string> { ["type"] = "event_new", ["screen"] = "home", ["quiz_type"] = "cultural", ["ref"] = seed.Event.ToString() }, message.Data);
        Assert.Contains(_logs.Linhas, l => l.StartsWith("Information: Push: trabalho", StringComparison.Ordinal) && l.Contains("tentativa 2: Sent", StringComparison.Ordinal));
        Assert.DoesNotContain(_logs.Linhas, l => l.Contains(seed.TokenValue, StringComparison.Ordinal) || l.Contains("Cultural", StringComparison.Ordinal));
    }

    [Fact]
    public void Politica_de_entrega_segue_o_ADR_0010_8_2()
    {
        var p = PushDeliverJob.DeliverPolicy;
        Assert.Equal((5, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(30), 20, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(4)),
            (p.MaxAttempts, p.MinBackoff, p.MaxBackoff, p.BatchSize, p.ItemTimeout, p.Lease));
    }

    public static TheoryData<string> Results => ["token", "payload", "transient", "account"];

    [Theory]
    [MemberData(nameof(Results))]
    public async Task Cada_resultado_da_porta_vira_o_resultado_da_fila_e_so_o_token_invalido_apaga_o_token(string kind)
    {
        var seed = await SeedAsync();
        _sender.Result = kind switch
        {
            "token" => new PushSendResult.TokenInvalid("token_unregistered"),
            "payload" => new PushSendResult.PayloadInvalid("payload_invalid"),
            "transient" => new PushSendResult.Transient("fcm_quota_exceeded", TimeSpan.FromMinutes(7)),
            _ => new PushSendResult.AccountProblem("fcm_third_party_auth"),
        };

        var result = await RunAsync(PushRules.Deliver(seed.EventNotification, seed.Token, At(12, day: 3), At(10)), At(10));

        JobResult expected = kind switch
        {
            "token" => new JobResult.Fail("token_unregistered"),
            "payload" => new JobResult.Fail("payload_invalid"),
            "transient" => new JobResult.Retry("fcm_quota_exceeded", At(10) + TimeSpan.FromMinutes(7)), // nunca antes do Retry-After
            _ => new JobResult.Suspend("fcm_third_party_auth", TimeSpan.FromMinutes(15)),
        };
        Assert.Equal(expected, result);
        await using var db = NewContext();
        Assert.Equal(kind != "token", await db.PushTokens.AnyAsync(t => t.Id == seed.Token, Ct));
        var level = kind is "payload" or "account" ? "Error" : kind == "transient" ? "Warning" : "Information";
        Assert.Contains(_logs.Linhas, l => l.StartsWith($"{level}: Push: trabalho", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Token_invalido_nao_apaga_o_registro_novo_do_mesmo_aparelho_feito_durante_o_envio()
    {
        var seed = await SeedAsync();
        _sender.Result = new PushSendResult.TokenInvalid("token_unregistered");
        _sender.During = async () =>
        {
            await using var db = NewContext(); // o aparelho se registrou de novo no meio: linha nova, outro Id, mesmo token
            db.PushTokens.Remove(await db.PushTokens.SingleAsync(t => t.Id == seed.Token, Ct));
            db.PushTokens.Add(new PushToken(seed.User, seed.TokenValue, "ios", At(10)));
            await db.SaveChangesAsync(Ct);
        };

        Assert.IsType<JobResult.Fail>(await RunAsync(PushRules.Deliver(seed.EventNotification, seed.Token, At(12, day: 3), At(10)), At(10)));

        await using var read = NewContext();
        Assert.Equal("ios", (await read.PushTokens.SingleAsync(t => t.Token == seed.TokenValue, Ct)).Platform);
    }

    [Fact]
    public async Task Depois_das_19h_espera_as_9h_e_condicao_que_nao_vale_mais_termina_sem_envio()
    {
        var seed = await SeedAsync();

        var late = Assert.IsType<JobResult.Retry>(await RunAsync(PushRules.Deliver(seed.EventNotification, seed.Token, At(12, day: 3), At(18)), At(19)));
        Assert.Equal((PushDeliverJob.OutsideWindow, (DateTimeOffset?)At(9, day: 1)), (late.ErrorCode, late.NotBefore)); // a fila expira se passar do prazo
        Assert.IsType<JobResult.Succeeded>(await RunAsync(PushRules.Deliver(seed.EventNotification, seed.Token, At(14, day: 3), At(13, day: 3)), At(13, day: 3))); // evento encerrado
        Assert.IsType<JobResult.Succeeded>(await RunAsync(PushRules.Deliver(seed.EventNotification, Guid.NewGuid(), At(12, day: 3), At(10)), At(10))); // token apagado
        Assert.IsType<JobResult.Succeeded>(await RunAsync(PushRules.Deliver(seed.EventNotification, seed.OtherToken, At(12, day: 3), At(10)), At(10))); // token de outro aluno
        var invalid = PushRules.Deliver(seed.EventNotification, seed.Token, At(12, day: 3), At(10)) with { Payload = new JobPayload() };
        Assert.Equal(new JobResult.Fail(PushDeliverJob.PayloadInvalid), await RunAsync(invalid, At(10)));
        Assert.Empty(_sender.Messages);
    }

    [Fact]
    public async Task Aviso_leva_o_corpo_gravado_e_sem_o_texto_apagado_pela_limpeza_nao_sai()
    {
        var seed = await SeedAsync();
        var deliver = PushRules.Deliver(seed.NoticeNotification, seed.Token, At(10, day: 1), At(10));

        Assert.IsType<JobResult.Succeeded>(await RunAsync(deliver, At(10)));
        await using (var db = NewContext())
        {
            // ignora-filtro: a preparação do teste roda sem usuário de painel, como o trabalhador.
            await db.PushNotices.IgnoreQueryFilters().ExecuteUpdateAsync(set => set.SetProperty(n => n.Body, (string?)null), Ct);
        }

        Assert.IsType<JobResult.Succeeded>(await RunAsync(deliver, At(11)));

        var message = Assert.Single(_sender.Messages);
        Assert.Equal(("Recado da sua unidade", "Recado sintético da unidade.", "notice", "home"), (message.Title, message.Body, message.Data["type"], message.Data["screen"]));
    }

    private sealed record Seed(Guid User, Guid Token, string TokenValue, Guid OtherToken, Guid Event, Guid EventNotification, Guid NoticeNotification);

    /// <summary>Aluno aprovado com um aparelho, outro aluno com outro aparelho, evento Cultural ativo por três dias e um aviso da unidade.</summary>
    private async Task<Seed> SeedAsync()
    {
        await using var db = NewContext();
        await db.Database.MigrateAsync(Ct);
        var unit = new Unit("Unidade Sintética");
        db.Add(unit);
        (AppUser, Student, PushToken) Add()
        {
            var user = new AppUser { UserName = $"aluno-{Guid.NewGuid():N}", UnitId = unit.Id };
            db.Add(user); // o Identity gera o id ao rastrear
            var student = new Student(user.Id, unit.Id, $"P-{Guid.NewGuid():N}"[..8], "Aluno Fictício", "Rua Sintética, 1",
                new DateOnly(2016, 1, 1), "Responsável Fictício", "5A", Day);
            student.ApproveByGuardian();
            var token = new PushToken(user.Id, $"token-sintetico-{Guid.NewGuid():N}", "android", At(8));
            db.AddRange(student, token);
            return (user, student, token);
        }

        var ((user, student, token), (_, _, other)) = (Add(), Add());
        var ev = new LiveEvent("Festival Sintético", "", QuizType.Cultural, At(12, day: 3), At(8));
        var notice = new PushNotice(user.Id, unit.Id, "Recado sintético da unidade.", At(9), At(9));
        var eventNotification = new PushNotification(student.Id, PushTrigger.EventNew, PushRules.RefKey(PushTrigger.EventNew, ev.Id.ToString()), Day, At(10));
        var noticeNotification = new PushNotification(student.Id, PushTrigger.Notice, PushRules.RefKey(PushTrigger.Notice, notice.Id.ToString()), Day, At(10));
        db.AddRange(ev, notice, eventNotification, noticeNotification);
        await db.SaveChangesAsync(Ct);
        return new(user.Id, token.Id, token.Token, other.Id, ev.Id, eventNotification.Id, noticeNotification.Id);
    }

    private sealed class Sender : IPushSender
    {
        public List<PushMessage> Messages { get; } = [];

        public PushSendResult Result { get; set; } = new PushSendResult.Sent("projects/p/messages/1");

        public Func<Task>? During { get; set; }

        public async Task<PushSendResult> SendAsync(PushMessage message, CancellationToken cancellationToken)
        {
            Messages.Add(message);
            await (During?.Invoke() ?? Task.CompletedTask);
            return Result;
        }
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
