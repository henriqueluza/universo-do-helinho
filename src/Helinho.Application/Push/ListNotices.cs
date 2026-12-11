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
}

public sealed record NoticeRow(
    Guid Id, string Author, string Unit, string? Body, DateTimeOffset CreatedAt, DateTimeOffset SendAt,
    DateTimeOffset? SentAt, int? Recipients, NoticeState State);

/// <summary>Nomes de quem escreveu os avisos (Identity fica fora da Application).</summary>
public interface IAuthorNames
{
    Task<IReadOnlyDictionary<Guid, string>> NamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);
}

/// <summary>Quantos alunos recebem um aviso: aprovados pelo responsável e com ao menos um aparelho (igual ao tratador).</summary>
public sealed record NoticeAudience(int All, IReadOnlyDictionary<Guid, int> ByUnit)
{
    public static async Task<NoticeAudience> CountAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        // O filtro de unidade do contexto faz o administrador contar só a própria.
        var byUnit = await db.Students.Where(s => s.GuardianApproved && db.PushTokens.Any(t => t.UserId == s.UserId))
            .GroupBy(s => s.UnitId).Select(g => new { Unit = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Unit, x => x.Count, cancellationToken);
        return new(byUnit.Values.Sum(), byUnit);
    }
}

/// <summary>Lista de avisos do painel: o filtro de unidade do contexto mostra ao administrador só os da unidade dele.</summary>
public static class ListNotices
{
    public const int Limit = 50;

    public static async Task<IReadOnlyList<NoticeRow>> HandleAsync(
        IAppDbContext db, IClock clock, IAuthorNames authors, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var notices = await db.PushNotices.AsNoTracking().OrderByDescending(n => n.CreatedAt).Take(Limit).ToListAsync(cancellationToken);
        var names = await authors.NamesAsync([.. notices.Select(n => n.AuthorUserId).Distinct()], cancellationToken);
        var units = await db.Units.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken);
        return [.. notices.Select(n => new NoticeRow(
            n.Id, names.GetValueOrDefault(n.AuthorUserId, "Conta removida"),
            n.UnitId is { } unit ? units.GetValueOrDefault(unit, "Unidade removida") : "Todas as unidades",
            n.Body, n.CreatedAt, n.SendAt, n.SentAt, n.RecipientCount,
            n.CancelledAt is not null ? NoticeState.Cancelled : n.SentAt is not null ? NoticeState.Sent
            : n.SendAt <= now ? NoticeState.Sending : NoticeState.Scheduled))];
    }
}
