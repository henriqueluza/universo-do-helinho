using System.Text.Json;
using Helinho.Application.Abstractions;
using Helinho.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Helinho.Application.Push;

/// <summary>
/// Tratador de <c>push.deliver</c> (ADR-0010 §8.1): confere de novo as condições (§5), monta a <see cref="PushMessage"/> e
/// chama <see cref="IPushSender"/>. O adaptador não loga nada; o log do envio é este, só com id do trabalho, tipo, tentativa,
/// classe do resultado e código (nunca token nem texto). Com <c>Off</c> a porta devolve <c>AccountProblem</c> e a raia é
/// suspensa sem gastar tentativa (<c>DisabledPushSender</c>).
/// </summary>
public sealed partial class PushDeliverJob(IAppDbContext db, IPushSender sender, TimeProvider time, ILogger<PushDeliverJob> logger)
    : IJobHandler
{
    public const string PayloadInvalid = "payload_invalid";
    public const string OutsideWindow = "outside_window";

    /// <summary>§8.2: 5 tentativas, <c>min(1 min × 2^(n−1), 30 min)</c> (±20% e o <c>Retry-After</c> ficam com a fila), lote 20, 10 s, posse 4 min.</summary>
    public static JobPolicy DeliverPolicy { get; } = new(
        MaxAttempts: 5, MinBackoff: TimeSpan.FromMinutes(1), MaxBackoff: TimeSpan.FromMinutes(30),
        BatchSize: 20, ItemTimeout: TimeSpan.FromSeconds(10), Lease: TimeSpan.FromMinutes(4));

    /// <summary>§4.2 e ADR-0003 §6.3: problema da conta pausa a raia inteira por 15 minutos.</summary>
    public static readonly TimeSpan AccountPause = TimeSpan.FromMinutes(15);

    public IReadOnlyCollection<string> Types { get; } = [PushRules.DeliverJobType];

    public JobPolicy Policy => DeliverPolicy;

    public async Task<JobResult> HandleAsync(JobContext job, CancellationToken cancellationToken)
    {
        if (job.SubjectId is not { } tokenId || NotificationId(job.Payload) is not { } notificationId)
        {
            return new JobResult.Fail(PayloadInvalid);
        }

        var now = time.GetUtcNow();
        if (!PushRules.IsInWindow(now))
        {
            // §6: a entrega que cairia depois das 19h espera as 9h; se passar do ExpiresAt, a fila a encerra como expirada.
            return new JobResult.Retry(OutsideWindow, PushRules.NextWindowStart(now));
        }

        var notification = await db.PushNotifications.AsNoTracking().FirstOrDefaultAsync(n => n.Id == notificationId, cancellationToken);
        var token = await db.PushTokens.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tokenId, cancellationToken);
        // ignora-filtro: o trabalhador da fila não tem usuário; o aluno é o da notificação, e o token precisa ainda ser dele.
        if (notification is null || token is null || !await db.Students.IgnoreQueryFilters().AnyAsync(
                s => s.Id == notification.StudentId && s.GuardianApproved && s.UserId == token.UserId, cancellationToken)
            || await ContentAsync(notification, now, cancellationToken) is not ({ } text, { } data))
        {
            return new JobResult.Succeeded(); // a condição não vale mais (§5): nada a enviar
        }

        var message = new PushMessage(token.Token, token.Platform, text.Title, text.Body, data, data["type"], job.ExpiresAt);
        var result = await sender.SendAsync(message, cancellationToken);
        var (level, code) = result switch
        {
            PushSendResult.Sent => (LogLevel.Information, "-"),
            PushSendResult.TokenInvalid r => (LogLevel.Information, r.Code),
            PushSendResult.Transient r => (LogLevel.Warning, r.Code),
            PushSendResult.PayloadInvalid r => (LogLevel.Error, r.Code),
            PushSendResult.AccountProblem r => (LogLevel.Error, r.Code),
            _ => throw new InvalidOperationException("Resultado de push fora do ADR-0010 §4.2."),
        };
        Sent(level, job.Id, job.Type, job.Attempts, result.GetType().Name, code);

        switch (result)
        {
            case PushSendResult.Sent sent:
                return new JobResult.Succeeded(sent.ExternalId);
            case PushSendResult.TokenInvalid:
                // §8.2: só apaga se ainda for o mesmo registro; um novo registro do mesmo aparelho tem outro Id e fica.
                await db.PushTokens.Where(t => t.Id == token.Id && t.Token == token.Token).ExecuteDeleteAsync(cancellationToken);
                return new JobResult.Fail(code);
            case PushSendResult.Transient transient:
                return new JobResult.Retry(code, transient.RetryAfter is { } wait ? now + wait : null);
            case PushSendResult.AccountProblem:
                return new JobResult.Suspend(code, AccountPause);
            default:
                return new JobResult.Fail(code); // PayloadInvalid: o defeito é nosso, o token fica (§4.2)
        }
    }

    /// <summary>Texto e os quatro campos de <c>data</c> da P24 (§10), sempre presentes; nulo se o evento ou o aviso já não valem.</summary>
    private async Task<(PushText, Dictionary<string, string>)?> ContentAsync(PushNotification notification, DateTimeOffset now, CancellationToken ct)
    {
        var reference = notification.RefKey[(notification.RefKey.IndexOf(':') + 1)..]; // RefKey = <gatilho>:<referência> (§5)
        static Dictionary<string, string> Data(string type, string screen, string quizType = "", string refValue = "") =>
            new() { ["type"] = type, ["screen"] = screen, ["quiz_type"] = quizType, ["ref"] = refValue };
        switch (notification.Trigger)
        {
            case PushTrigger.EventNew or PushTrigger.EventEnding:
                if (!Guid.TryParse(reference, out var eventId)) return null;
                var ev = await db.LiveEvents.AsNoTracking().FirstOrDefaultAsync(e => e.Id == eventId && e.EndsAt > now, ct);
                return ev is null ? null : (PushRules.Text(notification.Trigger, ev.QuizType),
                    Data(PushRules.Code(notification.Trigger), "home", ev.QuizType.ToString().ToLowerInvariant(), reference));
            case PushTrigger.DailyQuests:
                return (PushRules.Text(PushTrigger.DailyQuests), Data("daily_quests", "quests"));
            case PushTrigger.Badge:
                return (PushRules.Text(PushTrigger.Badge, badgeCode: reference), Data("badge_unlocked", "profile", refValue: reference));
            default:
                if (!Guid.TryParse(reference, out var noticeId)) return null;
                // ignora-filtro: o trabalhador da fila não tem usuário; o aviso é o da notificação, já distribuído por unidade.
                var notice = await db.PushNotices.IgnoreQueryFilters().AsNoTracking()
                    .FirstOrDefaultAsync(n => n.Id == noticeId && n.CancelledAt == null && n.Body != null, ct);
                return notice is null ? null
                    : (new PushText(PushRules.NoticeTitle(notice.UnitId is null), notice.Body!), Data("notice", "home", refValue: reference));
        }
    }

    private static Guid? NotificationId(JsonElement payload) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(PushRules.PayloadNotificationId, out var value)
        && value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var id) ? id : null;

    [LoggerMessage(Message = "Push: trabalho {JobId} ({JobType}), tentativa {Attempt}: {Result}, código {Code}.")]
    private partial void Sent(LogLevel level, Guid jobId, string jobType, int attempt, string result, string code);
}
