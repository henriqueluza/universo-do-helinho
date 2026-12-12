using Helinho.Application.Abstractions;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Application.Push;

/// <summary>Cancela um aviso até a distribuição começar: o cancelamento e a retirada do trabalho da fila saem na mesma gravação.</summary>
public static class CancelNotice
{
    public static async Task<NoticeResult> HandleAsync(
        IAppDbContext db, IJobQueue queue, ICurrentUser user, IClock clock, Guid noticeId, CancellationToken cancellationToken)
    {
        var isMaster = user.IsInRole(RoleNames.Master);
        if (user.UserId is not { } by || !(isMaster || user.IsInRole(RoleNames.Admin) && user.UnitId is not null))
        {
            return new(NoticeStatus.Forbidden);
        }

        // O filtro de unidade já esconde o aviso de outra unidade e o de todas; a segunda conferência é de propósito (IDOR).
        var notice = await db.PushNotices.FirstOrDefaultAsync(n => n.Id == noticeId, cancellationToken);
        if (notice is null || !(isMaster || notice.UnitId == user.UnitId))
        {
            return new(NoticeStatus.NotFound);
        }

        const string late = "Este recado já saiu ou já foi cancelado.";
        if (notice.SentAt is not null || notice.CancelledAt is not null)
        {
            return new(NoticeStatus.TooLate, late);
        }

        if (await queue.CancelPendingAsync(PushRules.FanoutJobType, notice.Id, cancellationToken) == 0)
        {
            return new(NoticeStatus.TooLate, late); // sem trabalho pendente: a distribuição já começou
        }

        notice.Cancel(clock.UtcNow, by);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return new(NoticeStatus.TooLate, late); // o trabalhador pegou o trabalho antes: vale o que gravou primeiro
        }

        return new(NoticeStatus.Done);
    }
}
