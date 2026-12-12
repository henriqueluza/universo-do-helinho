using Helinho.Application.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Application.Push;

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
