using Helinho.Application.Abstractions;
using Helinho.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Infrastructure.Push;

/// <summary>Nome de quem escreveu o aviso. O e-mail nunca sai daqui: nome de usuário com "@" (conta criada com o e-mail) vira o rótulo fixo.</summary>
public sealed class AuthorNames(AppDbContext db) : IAuthorNames
{
    public const string Hidden = "Administração";

    public async Task<IReadOnlyDictionary<Guid, string>> NamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) =>
        await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id) && u.UserName != null)
            .ToDictionaryAsync(u => u.Id, u => u.UserName!.Contains('@') ? Hidden : u.UserName!, cancellationToken);
}
