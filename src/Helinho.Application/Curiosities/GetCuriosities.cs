using Helinho.Application.Abstractions;
using Helinho.Application.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Application.Curiosities;

/// <summary>
/// Caso de uso do GET /curiosities (P20): até <see cref="MaxItems"/> curiosidades ativas, sorteadas a cada chamada.
/// O sorteio é feito no banco (ORDER BY random()), sem controle de repetição por aluno no MVP.
/// </summary>
public static class GetCuriosities
{
    public const int MaxItems = 10;

    public static async Task<CuriositiesResponse> HandleAsync(IAppDbContext db, CancellationToken cancellationToken)
    {
        var rows = await db.Curiosities
            .Where(c => c.IsActive)
            .OrderBy(_ => EF.Functions.Random())
            .Take(MaxItems)
            .Select(c => new { c.Code, c.QuizType, c.Text })
            .ToListAsync(cancellationToken);

        return new CuriositiesResponse(
            rows.Select(r => new CuriosityItem(r.Code, r.QuizType.ToString().ToLowerInvariant(), r.Text)).ToList());
    }
}
