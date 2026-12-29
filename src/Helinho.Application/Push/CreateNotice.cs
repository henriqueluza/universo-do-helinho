using Helinho.Application.Abstractions;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Application.Push;

public enum NoticeStatus
{
    Done,
    Invalid,
    LimitReached,
    Forbidden,
    NotFound,
    TooLate,
    Off,
}

/// <param name="Message">Texto para o campo ou a página; nunca carrega dado da conta.</param>
public sealed record NoticeResult(NoticeStatus Status, string? Message = null, DateTimeOffset? SendAt = null);

/// <summary>
/// Aviso manual (gatilho 5, ADR-0010 §7). A unidade do administrador vem do usuário autenticado, nunca do formulário;
/// só o master escolhe a unidade ou todas. Grava o aviso e o <c>push.fanout</c> juntos, com a primeira tentativa em <c>SendAt</c>.
/// </summary>
public static class CreateNotice
{
    /// <summary>Limite padrão por unidade por dia (§6); o do ambiente vem de <see cref="IPushAvailability.NoticeDailyLimit"/>.</summary>
    public const int DailyLimit = 2;
    public static readonly TimeSpan Delay = TimeSpan.FromMinutes(5);

    public static async Task<NoticeResult> HandleAsync(
        IAppDbContext db, IJobQueue queue, ICurrentUser user, IClock clock, IPushAvailability availability,
        Guid? unitId, string? body, CancellationToken cancellationToken)
    {
        if (!availability.IsEnabled)
        {
            return new(NoticeStatus.Off, "Envio de notificações desligado neste ambiente.");
        }

        var isMaster = user.IsInRole(RoleNames.Master);
        if (user.UserId is not { } author || !(isMaster || user.IsInRole(RoleNames.Admin) && user.UnitId is not null))
        {
            return new(NoticeStatus.Forbidden);
        }

        var target = isMaster ? unitId : user.UnitId;
        if (isMaster && target is { } chosen && !await db.Units.AnyAsync(u => u.Id == chosen, cancellationToken))
        {
            return new(NoticeStatus.Invalid, "Escolha uma unidade da lista.");
        }

        var (text, error) = NoticeText.Validate(body);
        if (text is null)
        {
            return new(NoticeStatus.Invalid, error);
        }

        var now = clock.UtcNow;
        var at = now + Delay;
        var sendAt = PushRules.IsInWindow(at) ? at : PushRules.NextWindowStart(at);

        // Um lock para a contagem e a gravação: duas confirmações ao mesmo tempo não passam do limite.
        // O lock é global (não por unidade) de propósito: o aviso do master para todas conta para cada unidade, então um lock por unidade deixaria passar a corrida master x administrador.
        await using var transaction = await db.BeginLockedTransactionAsync("push-notice-limit", cancellationToken);
        var limit = availability.NoticeDailyLimit;
        if (await LimitReachedAsync(db, target, sendAt, limit, cancellationToken))
        {
            return new(NoticeStatus.LimitReached, $"Cada unidade pode enviar até {limit} recados por dia. O limite deste dia já foi usado.");
        }

        var notice = new PushNotice(author, target, text, now, sendAt);
        db.PushNotices.Add(notice);
        var expires = PushRules.FanoutExpiresAt(PushTrigger.Notice, now, noticeSendAt: sendAt);
        await queue.EnqueueAsync(
            PushRules.Fanout(PushTrigger.Notice, notice.Id.ToString(), notice.Id, expires, now) with { NotBefore = sendAt }, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(NoticeStatus.Done, SendAt: sendAt);
    }

    /// <summary>Avisos do dia de envio, sem os cancelados. O do master (todas) conta para cada unidade; por isso lê sem o filtro de unidade.</summary>
    private static async Task<bool> LimitReachedAsync(IAppDbContext db, Guid? unitId, DateTimeOffset sendAt, int limit, CancellationToken ct)
    {
        var day = PushRules.LocalDay(sendAt);
        var (start, end) = (PushRules.At(day, TimeSpan.Zero), PushRules.At(day.AddDays(1), TimeSpan.Zero));
        // ignora-filtro: a contagem é da rede inteira, não só do que o autor enxerga; nada disso sai na resposta.
        var units = await db.PushNotices.IgnoreQueryFilters()
            .Where(n => n.CancelledAt == null && n.SendAt >= start && n.SendAt < end).Select(n => n.UnitId).ToListAsync(ct);
        var forAll = units.Count(u => u is null);
        if (unitId is { } one)
        {
            return forAll + units.Count(u => u == one) >= limit;
        }

        return forAll >= limit || units.Where(u => u is not null).GroupBy(u => u).Any(g => forAll + g.Count() >= limit);
    }
}
