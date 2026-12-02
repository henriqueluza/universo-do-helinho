using System.Globalization;
using Helinho.Application.Abstractions;
using Helinho.Application.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Application.Quizzes;

public enum BadgesStatus { Ok, InvalidPage, Forbidden }

public sealed record BadgesResult(BadgesStatus Status, BadgesResponse? Badges = null);

/// <summary>
/// Caso de uso do GET /user/badges?page=N (P11). Tamanho de página fixo no servidor (24: as seis conquistas cabem na página 1).
/// Página ausente = 1; menor que 1, não numérica ou fora de int é inválida (400); além do fim devolve lista vazia. Devolve as seis conquistas oficiais (P22); o desbloqueio está em <see cref="BadgeRules"/>.
/// </summary>
public static class GetUserBadges
{
    public const int PageSize = 24;
    public const string InvalidPageCode = "invalid_page";

    public static ErrorResponse CreateInvalidPageError() =>
        new(InvalidPageCode, "page deve ser um inteiro a partir de 1.");

    public static async Task<BadgesResult> HandleAsync(
        IAppDbContext db, ICurrentStudent current, string? page, CancellationToken cancellationToken)
    {
        var number = 1;
        if (page is not null
            && (!int.TryParse(page, NumberStyles.None, CultureInfo.InvariantCulture, out number) || number < 1))
        {
            return new BadgesResult(BadgesStatus.InvalidPage);
        }

        var studentId = current.StudentId;

        // ignora-filtro: a API do jogo não tem ICurrentUser de painel; o escopo é o próprio aluno do token (Id).
        if (!await db.Students.IgnoreQueryFilters().AnyAsync(s => s.Id == studentId, cancellationToken))
        {
            return new BadgesResult(BadgesStatus.Forbidden);
        }

        var total = await db.Badges.CountAsync(cancellationToken);
        var totalPages = (total + PageSize - 1) / PageSize;

        if (number > totalPages)
        {
            return new BadgesResult(BadgesStatus.Ok, new BadgesResponse([], number, totalPages));
        }

        var items = await db.Badges
            .OrderBy(b => b.Code)
            .Skip((number - 1) * PageSize)
            .Take(PageSize)
            .Select(b => new BadgeItem(
                b.Code, b.Title, db.StudentBadges.Any(sb => sb.StudentId == studentId && sb.BadgeId == b.Id), b.Visual))
            .ToListAsync(cancellationToken);

        return new BadgesResult(BadgesStatus.Ok, new BadgesResponse(items, number, totalPages));
    }
}
