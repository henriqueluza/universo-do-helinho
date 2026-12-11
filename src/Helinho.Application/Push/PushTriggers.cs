using Helinho.Application.Abstractions;
using Helinho.Domain.Entities;

namespace Helinho.Application.Push;

/// <summary>
/// Gatilhos 1 (evento novo) e 4 (conquista) do ADR-0010 §5: acrescentam o <c>push.fanout</c> de <see cref="PushRules.Fanout"/>
/// ao contexto <b>sem salvar</b> (ADR-0003 §5.5); quem chama grava junto com a regra de negócio. Com
/// <c>Push__Provider=Off</c> nada é enfileirado (§8.5).
/// </summary>
public sealed class PushTriggers(IJobQueue queue, IPushAvailability availability)
{
    /// <summary>Gatilho 1: vale até o fim do evento; janela, limite e adiamento ficam com o tratador.</summary>
    public async Task EventNewAsync(LiveEvent liveEvent, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (availability.IsEnabled)
        {
            await queue.EnqueueAsync(
                PushRules.Fanout(PushTrigger.EventNew, liveEvent.Id.ToString(), liveEvent.Id,
                    PushRules.FanoutExpiresAt(PushTrigger.EventNew, now, eventEndsAt: liveEvent.EndsAt), now),
                cancellationToken);
        }
    }

    /// <summary>
    /// Gatilho 4: só dentro da janela. Fora dela o tratador descartaria a conquista (§6), e depois das 19h a validade
    /// (19h do dia, §8.2) já passou.
    /// </summary>
    public async Task BadgeAsync(Guid studentId, string badgeCode, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (availability.IsEnabled && PushRules.IsInWindow(now))
        {
            await queue.EnqueueAsync(
                PushRules.Fanout(PushTrigger.Badge, badgeCode, studentId, PushRules.FanoutExpiresAt(PushTrigger.Badge, now), now),
                cancellationToken);
        }
    }
}
