using Helinho.Application.Push;
using Helinho.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Infrastructure.Push;

/// <summary>Nome de usuário de quem escreveu o aviso. Só o nome: e-mail e demais dados da conta não saem daqui.</summary>
public sealed class AuthorNames(AppDbContext db) : IAuthorNames
{
    public async Task<IReadOnlyDictionary<Guid, string>> NamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) =>
        await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id) && u.UserName != null)
            .ToDictionaryAsync(u => u.Id, u => u.UserName!, cancellationToken);
}
