using Helinho.Application.Abstractions;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Application.Push;

public enum NoticeState
{
    Scheduled,
    Sending,
    Sent,
    Cancelled,

    /// <summary>Saiu, mas só parte dos aparelhos foi aceita pelo provedor.</summary>
    Partial,

    /// <summary>Saiu e nenhuma entrega foi aceita pelo provedor.</summary>
    Failed,

    /// <summary>Saiu sem nenhum aluno com aparelho registrado.</summary>
    NoRecipients,
}

public sealed record NoticeRow(
    Guid Id, string Author, string Unit, string? Body, DateTimeOffset CreatedAt, DateTimeOffset SendAt,
    DateTimeOffset? SentAt, int? Recipients, NoticeState State);

/// <summary>
/// Lista de avisos do painel: o filtro de unidade do contexto mostra ao administrador só os da unidade dele. A situação de um
/// aviso que já saiu vem das entregas (<see cref="INoticeDeliveries"/>), não da distribuição: "enviado" é o provedor ter aceitado.
/// </summary>
public static class ListNotices
{
    public const int Limit = 50;

    public static async Task<IReadOnlyList<NoticeRow>> HandleAsync(
        IAppDbContext db, IClock clock, ICurrentUser user, IAuthorNames authors, INoticeDeliveries deliveries,
        CancellationToken cancellationToken)
    {
        if (!(user.IsInRole(RoleNames.Master) || user.IsInRole(RoleNames.Admin) && user.UnitId is not null))
        {
            return [];
        }

        var now = clock.UtcNow;
        var notices = await db.PushNotices.AsNoTracking().OrderByDescending(n => n.CreatedAt).Take(Limit).ToListAsync(cancellationToken);
        var names = await authors.NamesAsync([.. notices.Select(n => n.AuthorUserId).Distinct()], cancellationToken);
        var unitIds = notices.Where(n => n.UnitId is not null).Select(n => n.UnitId!.Value).Distinct().ToList();
        var units = await db.Units.AsNoTracking().Where(u => unitIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken);
        var counts = await deliveries.CountAsync([.. notices.Where(n => n.SentAt is not null && n.CancelledAt is null).Select(n => n.Id)], cancellationToken);
        return [.. notices.Select(n => new NoticeRow(
            n.Id, names.GetValueOrDefault(n.AuthorUserId, "Conta removida"),
            n.UnitId is { } unit ? units.GetValueOrDefault(unit, "Unidade removida") : "Todas as unidades",
            n.Body, n.CreatedAt, n.SendAt, n.SentAt, n.RecipientCount,
            n.CancelledAt is not null ? NoticeState.Cancelled : n.SentAt is not null ? SentState(n.RecipientCount, counts.GetValueOrDefault(n.Id))
            : n.SendAt <= now ? NoticeState.Sending : NoticeState.Scheduled))];
    }

    /// <summary>Sem contagem (a fila já foi limpa), vale o que a distribuição gravou.</summary>
    private static NoticeState SentState(int? recipients, NoticeDelivery? delivery) => (recipients, delivery) switch
    {
        (0, _) => NoticeState.NoRecipients,
        (_, null) => NoticeState.Sent,
        (_, { Pending: > 0 }) => NoticeState.Sending,
        (_, { Delivered: 0 }) => NoticeState.Failed,
        (_, { Failed: > 0 }) => NoticeState.Partial,
        _ => NoticeState.Sent,
    };
}
