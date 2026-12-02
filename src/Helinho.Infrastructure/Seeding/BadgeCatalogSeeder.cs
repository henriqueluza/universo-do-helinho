using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Infrastructure.Seeding;

/// <summary>Garante as seis conquistas oficiais (P22). Conteúdo, não dado sintético: roda em qualquer ambiente, sem apagar nada.</summary>
public static class BadgeCatalogSeeder
{
    public static async Task EnsureAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var codes = (await db.Badges.Select(b => b.Code).ToListAsync(cancellationToken)).ToHashSet();
        foreach (var (code, title) in BadgeCatalog.All.Where(b => !codes.Contains(b.Code)))
        {
            db.Badges.Add(new Badge(code, title, code));
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Só para ambientes sintéticos: remove selos fora do catálogo e as conquistas de aluno ligadas a eles.</summary>
    public static async Task RemoveOutsideCatalogAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var official = BadgeCatalog.All.Select(b => b.Code).ToList();
        var stray = db.Badges.Where(b => !official.Contains(b.Code)).Select(b => b.Id);
        await db.StudentBadges.Where(sb => stray.Contains(sb.BadgeId)).ExecuteDeleteAsync(cancellationToken);
        await db.Badges.Where(b => !official.Contains(b.Code)).ExecuteDeleteAsync(cancellationToken);
    }
}
