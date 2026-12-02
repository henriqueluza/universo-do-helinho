using Helinho.Application.Abstractions;
using Helinho.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Application.Ai;

/// <param name="Suggestions">Sugestões descartadas que tiveram o texto apagado nesta passada.</param>
/// <param name="Subjects">Pedidos que tiveram o assunto apagado nesta passada.</param>
public sealed record AiRetentionResult(int Suggestions, int Subjects);

/// <summary>
/// Retenção da IA (ADR-0004 §9.2, D7; pendência IA-2 decidida em 01/12/2026): 30 dias depois da decisão, o texto da
/// sugestão descartada é apagado e a linha fica com quem, quando e a decisão; 30 dias depois do pedido, o assunto
/// digitado é apagado. Roda mesmo com a IA desligada: o prazo vale para o que já está guardado. Idempotente.
/// </summary>
public static class AiRetention
{
    public static readonly TimeSpan Period = TimeSpan.FromDays(30);

    public static async Task<AiRetentionResult> PurgeAsync(IAppDbContext db, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var cutoff = now.ToUniversalTime() - Period;
        var purgedAt = now.ToUniversalTime();

        var suggestions = await db.AiQuestionSuggestions
            .Where(s => s.Status == AiSuggestionStatus.Discarded && s.ContentPurgedAt == null && s.DecidedAt < cutoff)
            .ExecuteUpdateAsync(set => set
                .SetProperty(s => s.Statement, "")
                .SetProperty(s => s.OptionA, "")
                .SetProperty(s => s.OptionB, "")
                .SetProperty(s => s.OptionC, "")
                .SetProperty(s => s.OptionD, "")
                .SetProperty(s => s.Explanation, "")
                .SetProperty(s => s.ContentPurgedAt, purgedAt), cancellationToken);

        var subjects = await db.AiGenerationJobs
            .Where(j => j.Subject != null && j.CreatedAt < cutoff)
            .ExecuteUpdateAsync(set => set.SetProperty(j => j.Subject, (string?)null), cancellationToken);

        return new(suggestions, subjects);
    }
}
