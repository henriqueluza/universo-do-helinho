using Helinho.Domain;
using Helinho.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;

namespace Helinho.Infrastructure.Identidade;

/// <summary>
/// Cria o primeiro master sem o seed (Issue #222): só quando não existe nenhum master, e nunca troca a senha de quem já existe.
/// A senha passa pelos validadores do Identity e só é gravada como hash.
/// </summary>
public sealed class FirstMasterAccount(AppDbContext db, UserManager<AppUser> users, RoleManager<IdentityRole<Guid>> roles)
{
    /// <summary>Devolve <c>null</c> quando já existe master (nada é gravado), a lista vazia quando criou, ou os códigos de erro do Identity.</summary>
    public async Task<IReadOnlyList<string>?> CreateAsync(string email, string password, CancellationToken cancellationToken)
    {
        // Lock de transação: duas execuções paralelas não criam dois masters.
        await using var transaction = await db.BeginLockedTransactionAsync("first-master", cancellationToken);

        // Sem o seed, os papéis não existem: o master precisa deles para entrar no painel e cadastrar administradores.
        foreach (var role in new[] { RoleNames.Master, RoleNames.Admin, RoleNames.Student })
        {
            if (!await roles.RoleExistsAsync(role))
            {
                await roles.CreateAsync(new IdentityRole<Guid>(role) { Id = Guid.NewGuid() });
            }
        }

        if ((await users.GetUsersInRoleAsync(RoleNames.Master)).Count > 0)
        {
            return null;
        }

        var user = new AppUser { Id = Guid.NewGuid(), UserName = email, Email = email, EmailConfirmed = true };
        var result = await users.CreateAsync(user, password);
        if (result.Succeeded)
        {
            result = await users.AddToRoleAsync(user, RoleNames.Master);
        }

        if (!result.Succeeded)
        {
            return result.Errors.Select(e => e.Code).ToList(); // a transação é desfeita no Dispose
        }

        await transaction.CommitAsync(cancellationToken);
        return [];
    }
}
