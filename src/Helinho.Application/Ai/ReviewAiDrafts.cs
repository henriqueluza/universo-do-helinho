using Helinho.Application.Abstractions;
using Helinho.Application.Questions;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Helinho.Application.Ai;

/// <summary>
/// <see cref="AlreadyReviewed"/>: outra decisão chegou antes (ou o texto já foi apagado pela retenção).
/// <see cref="Duplicate"/>: já existe questão do mesmo tipo e faixa com o mesmo enunciado; a pessoa edita ou descarta.
/// </summary>
public enum AiDraftDecisionStatus
{
    Done,
    NotFound,
    AlreadyReviewed,
    Duplicate,
    Disabled,
    Forbidden,
}

/// <param name="QuestionId">A questão criada, ao aprovar ou ao salvar a edição.</param>
public sealed record AiDraftDecision(AiDraftDecisionStatus Status, Guid? QuestionId = null);

public enum AiBulkApprovalStatus
{
    /// <summary>A decisão foi tomada (pode ter aprovado zero, se todas eram repetidas ou inválidas).</summary>
    Done,
    NotFound,
    Disabled,
    Forbidden,

    /// <summary>A quantidade pendente já não é a que a pessoa confirmou (outra decisão, envio repetido): nada foi aprovado.</summary>
    Changed,
}

/// <param name="Approved">Questões criadas.</param>
/// <param name="DuplicatesInDatabase">Ficaram pendentes por repetir uma questão que já existe.</param>
/// <param name="DuplicatesInBatch">Ficaram pendentes por repetir outra sugestão aprovada neste mesmo lote.</param>
/// <param name="Invalid">Ficaram pendentes por o domínio recusar o conteúdo.</param>
public sealed record AiBulkApproval(AiBulkApprovalStatus Status, int Approved = 0, int DuplicatesInDatabase = 0, int DuplicatesInBatch = 0, int Invalid = 0)
{
    public int Remaining => DuplicatesInDatabase + DuplicatesInBatch + Invalid;
}

/// <summary>
/// Revisão humana das sugestões (ADR-0004 §9.3): é o único caminho pelo qual texto gerado por IA vira
/// <see cref="Question"/>. Cada decisão é uma gravação só e só vale a partir de <see cref="AiSuggestionStatus.Pending"/>.
/// </summary>
public sealed class ReviewAiDrafts(IAppDbContext db, IClock clock, ICurrentUser user, IOptions<AiOptions> options)
{
    /// <summary>Cria a questão já aprovada, com a proveniência, e marca a sugestão como aprovada.</summary>
    public Task<AiDraftDecision> ApproveAsync(Guid suggestionId, CancellationToken cancellationToken) =>
        DecideAsync(suggestionId, async (suggestion, job, userId, now) =>
        {
            // §8: a checagem roda de novo, porque uma questão igual pode ter sido criada entre a geração e a revisão.
            var statement = QuestionDraftValidator.Normalize(suggestion.Statement);
            var existing = await QuestionDraftValidator.ListExistingStatementsAsync(db, job.QuizType, job.AgeBand, cancellationToken);
            if (existing.Any(other => QuestionDraftValidator.Normalize(other) == statement))
            {
                return new AiDraftDecision(AiDraftDecisionStatus.Duplicate);
            }

            var question = NewQuestion(job, job.QuizType, job.AgeBand, suggestion.Statement, suggestion.Explanation,
                [.. suggestion.Options.Select((label, index) => (label, index == suggestion.CorrectIndex))]);
            question.Approve();
            suggestion.Approve(userId, question.Id, now);
            return new AiDraftDecision(AiDraftDecisionStatus.Done, question.Id);
        }, cancellationToken);

    /// <summary>
    /// "Aprovar todas" (ADR-0009 §2): cada sugestão pendente do pedido passa pela regra da aprovação individual
    /// (<see cref="Question.FromAi"/>, deduplicação contra o banco e contra as já aprovadas neste lote). A repetida ou
    /// inválida continua pendente. Uma gravação só; se outra decisão chegar no meio, nada é aprovado.
    /// </summary>
    /// <param name="expectedPending">Quantas a pessoa viu na confirmação; se mudou, nada é aprovado.</param>
    public async Task<AiBulkApproval> ApproveAllAsync(Guid jobId, int expectedPending, CancellationToken cancellationToken)
    {
        if (!options.Value.IsEnabled)
        {
            return new AiBulkApproval(AiBulkApprovalStatus.Disabled);
        }

        if (AiAccess.Reviewer(user) is not { } userId)
        {
            return new AiBulkApproval(AiBulkApprovalStatus.Forbidden);
        }

        if (await db.AiGenerationJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == jobId && j.Kind == AiJobKind.Batch, cancellationToken) is not { } job)
        {
            return new AiBulkApproval(AiBulkApprovalStatus.NotFound);
        }

        var pending = await db.AiQuestionSuggestions
            .Where(s => s.JobId == jobId && s.Status == AiSuggestionStatus.Pending && s.ContentPurgedAt == null)
            .OrderBy(s => s.Position).ToListAsync(cancellationToken);
        if (pending.Count != expectedPending || pending.Count == 0)
        {
            return new AiBulkApproval(AiBulkApprovalStatus.Changed);
        }

        var existing = (await QuestionDraftValidator.ListExistingStatementsAsync(db, job.QuizType, job.AgeBand, cancellationToken))
            .Select(QuestionDraftValidator.Normalize).ToHashSet(StringComparer.Ordinal);
        var inBatch = new HashSet<string>(StringComparer.Ordinal);
        var (approved, duplicatesInDatabase, duplicatesInBatch, invalid) = (0, 0, 0, 0);
        var now = clock.UtcNow;
        foreach (var suggestion in pending)
        {
            var key = QuestionDraftValidator.Normalize(suggestion.Statement);
            if (existing.Contains(key))
            {
                duplicatesInDatabase++;
                continue;
            }

            if (inBatch.Contains(key))
            {
                duplicatesInBatch++;
                continue;
            }

            Question question;
            try
            {
                question = Question.FromAi(job.QuizType, job.AgeBand, suggestion.Statement, suggestion.Explanation,
                    [.. suggestion.Options.Select((label, index) => (label, index == suggestion.CorrectIndex))], job.Id,
                    job.PromptVersion ?? throw new InvalidOperationException("Pedido de IA sem versão do prompt."),
                    job.FinishedAt ?? throw new InvalidOperationException("Pedido de IA sem hora de conclusão."));
            }
            catch (DomainException)
            {
                invalid++;
                continue;
            }

            db.Questions.Add(question);
            question.Approve();
            suggestion.Approve(userId, question.Id, now);
            inBatch.Add(key);
            approved++;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return new AiBulkApproval(AiBulkApprovalStatus.Done, Approved: approved, DuplicatesInDatabase: duplicatesInDatabase, DuplicatesInBatch: duplicatesInBatch, Invalid: invalid);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Outra pessoa decidiu alguma das sugestões ao mesmo tempo: a gravação é recusada inteira.
            return new AiBulkApproval(AiBulkApprovalStatus.Changed);
        }
    }

    public Task<AiDraftDecision> DiscardAsync(Guid suggestionId, CancellationToken cancellationToken) =>
        DecideAsync(suggestionId, (suggestion, _, userId, now) =>
        {
            suggestion.Discard(userId, now);
            return Task.FromResult(new AiDraftDecision(AiDraftDecisionStatus.Done));
        }, cancellationToken);

    /// <summary>
    /// Salva o criador aberto a partir da sugestão: a questão nasce em rascunho, com origem IA, e a sugestão vira editada.
    /// Nada é gravado ao abrir o formulário; se a pessoa cancelar, a sugestão continua pendente.
    /// </summary>
    /// <exception cref="DomainException">Dado inválido, pelas mesmas regras de <see cref="SaveQuestion"/>.</exception>
    public Task<AiDraftDecision> SaveEditedAsync(
        Guid suggestionId, QuizType quizType, AgeBand ageBand, string? statement, string? explanation,
        IReadOnlyList<string?> options, int? correctIndex, CancellationToken cancellationToken) =>
        DecideAsync(suggestionId, (suggestion, job, userId, now) =>
        {
            var items = SaveQuestion.ValidatedOptions(quizType, ageBand, statement, explanation, options, correctIndex);
            var question = NewQuestion(job, quizType, ageBand, statement ?? "", explanation ?? "", items);
            suggestion.MarkEdited(userId, question.Id, now);
            return Task.FromResult(new AiDraftDecision(AiDraftDecisionStatus.Done, question.Id));
        }, cancellationToken);

    private Question NewQuestion(
        AiGenerationJob job, QuizType quizType, AgeBand ageBand, string statement, string explanation, IReadOnlyList<(string, bool)> items)
    {
        // A sugestão só existe em pedido concluído com sucesso, que tem versão do prompt e hora de conclusão.
        var question = Question.FromAi(quizType, ageBand, statement, explanation, items, job.Id,
            job.PromptVersion ?? throw new InvalidOperationException("Pedido de IA sem versão do prompt."),
            job.FinishedAt ?? throw new InvalidOperationException("Pedido de IA sem hora de conclusão."));
        db.Questions.Add(question);
        return question;
    }

    private async Task<AiDraftDecision> DecideAsync(
        Guid suggestionId, Func<AiQuestionSuggestion, AiGenerationJob, Guid, DateTimeOffset, Task<AiDraftDecision>> decide,
        CancellationToken cancellationToken)
    {
        if (!options.Value.IsEnabled)
        {
            return new AiDraftDecision(AiDraftDecisionStatus.Disabled);
        }

        if (AiAccess.Reviewer(user) is not { } userId)
        {
            return new AiDraftDecision(AiDraftDecisionStatus.Forbidden);
        }

        if (await db.AiQuestionSuggestions.FirstOrDefaultAsync(s => s.Id == suggestionId, cancellationToken) is not { } suggestion)
        {
            return new AiDraftDecision(AiDraftDecisionStatus.NotFound);
        }

        if (suggestion.Status != AiSuggestionStatus.Pending || suggestion.ContentPurgedAt is not null)
        {
            return new AiDraftDecision(AiDraftDecisionStatus.AlreadyReviewed);
        }

        var job = await db.AiGenerationJobs.AsNoTracking().FirstAsync(j => j.Id == suggestion.JobId, cancellationToken);
        var decision = await decide(suggestion, job, userId, clock.UtcNow);
        if (decision.Status != AiDraftDecisionStatus.Done)
        {
            return decision;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return decision;
        }
        catch (DbUpdateConcurrencyException)
        {
            // Duas pessoas decidiram ao mesmo tempo: o Status é token de concorrência, e a gravação recusada é inteira
            // (a questão desta decisão também não entra).
            return new AiDraftDecision(AiDraftDecisionStatus.AlreadyReviewed);
        }
    }
}
