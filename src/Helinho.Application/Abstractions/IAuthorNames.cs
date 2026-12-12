namespace Helinho.Application.Abstractions;

/// <summary>Nomes de quem escreveu os avisos (Identity fica fora da Application).</summary>
public interface IAuthorNames
{
    Task<IReadOnlyDictionary<Guid, string>> NamesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);
}
