using Helinho.Application.Abstractions;
using Helinho.Application.Push;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Infrastructure.Push;

/// <summary>
/// Conta as entregas de cada aviso pela fila: a chave do <c>push.deliver</c> é <c>push.deliver:&lt;notificação&gt;:&lt;aparelho&gt;</c>
/// (<see cref="PushRules.Deliver"/>). Entregue é o trabalho concluído com o id que o provedor devolveu; concluído sem id é
/// a entrega descartada na reconferência (ADR-0010 §5), que não saiu.
/// </summary>
public sealed class NoticeDeliveries(AppDbContext db) : INoticeDeliveries
{
    /// <summary><c>push.deliver:</c> + o id da notificação (36 caracteres) + <c>:</c>.</summary>
    private static readonly int PrefixLength = PushRules.DeliverJobType.Length + 38;

    public async Task<IReadOnlyDictionary<Guid, NoticeDelivery>> CountAsync(IReadOnlyCollection<Guid> noticeIds, CancellationToken cancellationToken)
    {
        var notices = noticeIds.ToDictionary(id => PushRules.RefKey(PushTrigger.Notice, id.ToString()));
        var refKeys = notices.Keys.ToList();
        var notifications = await db.PushNotifications.AsNoTracking()
            .Where(n => n.Trigger == PushTrigger.Notice && refKeys.Contains(n.RefKey))
            .Select(n => new { n.Id, n.RefKey }).ToListAsync(cancellationToken);
        var prefixes = notifications.ToDictionary(n => $"{PushRules.DeliverJobType}:{n.Id}:", n => notices[n.RefKey]);
        var keys = prefixes.Keys.ToList();
        var length = PrefixLength;
        var jobs = await db.QueueJobs.AsNoTracking()
            .Where(j => j.Type == PushRules.DeliverJobType && j.IdempotencyKey != null && keys.Contains(j.IdempotencyKey.Substring(0, length)))
            .Select(j => new { Prefix = j.IdempotencyKey!.Substring(0, length), j.Status, j.ExternalId }).ToListAsync(cancellationToken);
        return jobs.GroupBy(j => prefixes[j.Prefix]).ToDictionary(g => g.Key, g => new NoticeDelivery(
            Delivered: g.Count(j => j.Status == QueueJobStatus.Succeeded && j.ExternalId != null),
            Failed: g.Count(j => j.Status is QueueJobStatus.Failed or QueueJobStatus.Cancelled || (j.Status == QueueJobStatus.Succeeded && j.ExternalId == null)),
            Pending: g.Count(j => j.Status is QueueJobStatus.Pending or QueueJobStatus.Processing)));
    }
}
