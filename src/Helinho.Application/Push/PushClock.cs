using System.Globalization;
using Helinho.Application.Abstractions;
using Helinho.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Application.Push;

/// <summary>
/// Relógio do push (ADR-0010 §8.3): a cada minuto, dentro da janela e com o push ligado, enfileira os <c>push.fanout</c> dos
/// gatilhos 2 (evento terminando) e 3 (missões do dia). Quem recebe é decidido pelo tratador; aqui só nasce o trabalho.
/// </summary>
public sealed class PushClock(IAppDbContext db, IJobQueue queue, IPushAvailability availability, TimeProvider time)
{
    /// <summary>§8.3: o trabalhador da fila roda uma volta por minuto.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <summary>PROPOSTA (§5, gatilho 3): o lembrete sai a partir das 17h de Brasília.</summary>
    public static readonly TimeSpan DailyQuestsAt = TimeSpan.FromHours(17);

    /// <summary>§5, gatilho 2: avisa quando faltam 24 horas; evento criado com 24 horas ou menos já foi avisado pelo gatilho 1.</summary>
    public static readonly TimeSpan EndingNotice = TimeSpan.FromHours(24);

    /// <summary>
    /// Uma volta; devolve quantos trabalhos entraram. Grava um pedido por vez: chave já usada (volta anterior ou outra réplica)
    /// é pulada. Se outra réplica gravar a mesma chave entre a conferência e a gravação, o índice único recusa e
    /// <c>SaveChanges</c> lança <see cref="DbUpdateException"/>: quem chama repete a volta num contexto novo, que pula a chave.
    /// </summary>
    public async Task<int> TickAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        if (!availability.IsEnabled || !PushRules.IsInWindow(now))
        {
            return 0; // §8.5: desligado, nada nasce; §6: gatilhos 2 e 3 só são criados dentro da janela
        }

        var created = 0;
        foreach (var request in await DueAsync(now, cancellationToken))
        {
            if (await queue.EnqueueAsync(request, cancellationToken) is not null)
            {
                await db.SaveChangesAsync(cancellationToken);
                created++;
            }
        }

        return created;
    }

    /// <summary>Evento terminando antes do lembrete: se ficarem prontos juntos, a fila os pega na ordem de prioridade (§6).</summary>
    private async Task<List<JobRequest>> DueAsync(DateTimeOffset now, CancellationToken ct)
    {
        var horizon = now + EndingNotice;
        var events = await db.LiveEvents.Where(e => e.EndsAt > now && e.EndsAt <= horizon)
            .OrderBy(e => e.EndsAt).Select(e => new { e.Id, e.EndsAt, e.CreatedAt }).ToListAsync(ct);
        var due = events.Where(e => e.EndsAt - e.CreatedAt > EndingNotice)
            .Select(e => PushRules.Fanout(PushTrigger.EventEnding, e.Id.ToString(), e.Id,
                PushRules.FanoutExpiresAt(PushTrigger.EventEnding, now, e.EndsAt), now))
            .ToList();
        var day = PushRules.LocalDay(now);
        if (now >= PushRules.At(day, DailyQuestsAt) && await db.DailyQuests.AnyAsync(ct))
        {
            due.Add(PushRules.Fanout(PushTrigger.DailyQuests, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), null,
                PushRules.FanoutExpiresAt(PushTrigger.DailyQuests, now), now));
        }

        return due;
    }
}
