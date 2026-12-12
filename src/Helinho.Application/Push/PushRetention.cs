using Helinho.Application.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Application.Push;

/// <param name="Tokens">Tokens apagados por estarem sem novo registro há 90 dias.</param>
/// <param name="Notifications">Notificações apagadas por terem mais de 30 dias.</param>
/// <param name="Notices">Avisos que tiveram o texto apagado nesta passada.</param>
public sealed record PushRetentionResult(int Tokens, int Notifications, int Notices);

/// <summary>
/// Limpeza do push (ADR-0010 §8.4), na limpeza diária do trabalhador (ADR-0003 §5.6). Roda mesmo com o push desligado:
/// o prazo vale para o que já está guardado. Idempotente. O aviso perde só o texto: autor, datas e contagem ficam (§7).
/// </summary>
public static class PushRetention
{
    /// <summary>PROPOSTA (§8.4): token parado é descartado, como o FCM recomenda.</summary>
    public static readonly TimeSpan TokenIdle = TimeSpan.FromDays(90);

    public static readonly TimeSpan NotificationPeriod = TimeSpan.FromDays(30);

    public static readonly TimeSpan NoticeBodyPeriod = TimeSpan.FromDays(30);

    public static async Task<PushRetentionResult> PurgeAsync(IAppDbContext db, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var utc = now.ToUniversalTime();
        var (idle, old, noticeCutoff) = (utc - TokenIdle, utc - NotificationPeriod, utc - NoticeBodyPeriod);

        var tokens = await db.PushTokens.Where(t => t.RegisteredAt < idle).ExecuteDeleteAsync(cancellationToken);
        var notifications = await db.PushNotifications.Where(n => n.CreatedAt < old).ExecuteDeleteAsync(cancellationToken);
        // ignora-filtro: o trabalhador não tem usuário; a limpeza vale para os avisos de todas as unidades.
        var notices = await db.PushNotices.IgnoreQueryFilters()
            .Where(n => n.Body != null && (n.SentAt < noticeCutoff || n.CancelledAt < noticeCutoff))
            .ExecuteUpdateAsync(set => set.SetProperty(n => n.Body, (string?)null), cancellationToken);
        return new(tokens, notifications, notices);
    }
}
