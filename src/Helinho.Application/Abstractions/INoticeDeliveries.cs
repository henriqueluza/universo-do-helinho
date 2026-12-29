namespace Helinho.Application.Abstractions;

/// <summary>
/// Entregas de um aviso manual, contadas pelos trabalhos <c>push.deliver</c> (ADR-0010 §8.1): <see cref="Delivered"/> são as
/// que o provedor aceitou, <see cref="Failed"/> as recusadas, esgotadas ou descartadas, <see cref="Pending"/> as que ainda vão sair.
/// </summary>
public sealed record NoticeDelivery(int Delivered, int Failed, int Pending);

/// <summary>Resultado das entregas por aviso. Aviso sem trabalho na fila (ainda não distribuído, ou já limpo) fica fora do dicionário.</summary>
public interface INoticeDeliveries
{
    Task<IReadOnlyDictionary<Guid, NoticeDelivery>> CountAsync(IReadOnlyCollection<Guid> noticeIds, CancellationToken cancellationToken);
}
