using Helinho.Application.Abstractions;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Application.Painel;

public sealed record CuriosityRow(Guid Id, string Code, QuizType QuizType, string Text, bool IsActive);

/// <summary>Curiosidades no painel (P20): listar, criar, editar e ativar/desativar. Só as ativas entram no sorteio do jogo.</summary>
public static class ManageCuriosities
{
    public static async Task<IReadOnlyList<CuriosityRow>> ListAsync(IAppDbContext db, QuizType? type, CancellationToken cancellationToken)
    {
        var query = db.Curiosities.AsQueryable();
        if (type is { } t)
        {
            query = query.Where(c => c.QuizType == t);
        }

        return await query
            .OrderBy(c => c.QuizType).ThenBy(c => c.Code)
            .Select(c => new CuriosityRow(c.Id, c.Code, c.QuizType, c.Text, c.IsActive))
            .ToListAsync(cancellationToken);
    }

    public static async Task<CuriosityRow?> FindAsync(IAppDbContext db, Guid id, CancellationToken cancellationToken) =>
        await db.Curiosities
            .Where(c => c.Id == id)
            .Select(c => new CuriosityRow(c.Id, c.Code, c.QuizType, c.Text, c.IsActive))
            .SingleOrDefaultAsync(cancellationToken);

    /// <summary>Cria ativa, com código <c>cur-xxx-NNN</c> (mesmo formato do seed) gerado a partir do maior número do tema.</summary>
    /// <exception cref="DomainException">Texto vazio ou acima do limite.</exception>
    public static async Task<CuriosityRow> CreateAsync(IAppDbContext db, QuizType type, string text, CancellationToken cancellationToken)
    {
        var prefix = $"cur-{CodeTag(type)}-";
        var codes = await db.Curiosities.Where(c => c.Code.StartsWith(prefix)).Select(c => c.Code).ToListAsync(cancellationToken);
        var next = codes
            .Select(code => int.TryParse(code.AsSpan(prefix.Length), out var n) ? n : 0)
            .DefaultIfEmpty(0)
            .Max() + 1;

        var curiosity = new Curiosity($"{prefix}{next:D3}", type, text, true);
        curiosity.Update(type, text); // valida o limite do texto
        db.Curiosities.Add(curiosity);
        await db.SaveChangesAsync(cancellationToken);
        return new CuriosityRow(curiosity.Id, curiosity.Code, curiosity.QuizType, curiosity.Text, curiosity.IsActive);
    }

    /// <returns>Falso se a curiosidade não existe; <see cref="DomainException"/> se o texto for inválido.</returns>
    public static async Task<bool> UpdateAsync(IAppDbContext db, Guid id, QuizType type, string text, CancellationToken cancellationToken)
    {
        var curiosity = await db.Curiosities.SingleOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (curiosity is null)
        {
            return false;
        }

        curiosity.Update(type, text);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public static async Task<bool> SetActiveAsync(IAppDbContext db, Guid id, bool active, CancellationToken cancellationToken)
    {
        var curiosity = await db.Curiosities.SingleOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (curiosity is null)
        {
            return false;
        }

        curiosity.SetActive(active);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private static string CodeTag(QuizType type) => type switch
    {
        QuizType.Ambiental => "amb",
        QuizType.Conhecimento => "con",
        QuizType.Esportivo => "esp",
        QuizType.Cultural => "cul",
        QuizType.Diversidade => "div",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Tipo de quiz sem prefixo de código."),
    };
}
