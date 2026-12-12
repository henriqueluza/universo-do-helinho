using Helinho.Application.Abstractions;
using Helinho.Application.Push;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Application.Quizzes;

/// <summary>Dados da resposta que está sendo gravada, ainda não persistida, para avaliar as conquistas (P22).</summary>
public sealed record BadgeContext(
    Guid StudentId, QuizType Type, bool IsCorrect, bool TimedOut, bool SessionCompleted, int XpAfter, DateTimeOffset Now);

/// <summary>
/// Regras de desbloqueio das seis conquistas oficiais (P22), avaliadas na mesma gravação do POST /quiz/{id}/answer.
/// As contagens somam a resposta atual (ainda não gravada) às já gravadas. Só respostas com alternativa contam,
/// exceto a conclusão da sessão de diversidade (<c>leitor-da-lia</c>). <c>visitou-o-atelie</c> = primeira resposta em cultural.
/// Cada selo é concedido uma vez (índice único aluno+selo + checagem prévia). Cada selo novo enfileira o push da conquista
/// (ADR-0010 §5, gatilho 4) na mesma gravação.
/// </summary>
public static class BadgeRules
{
    public const int AmbientalCorrectGoal = 10;
    public const int AnswersGoal = 100;
    public const int LevelGoal = 10;

    private static readonly string[] BadgeCatalogCodes = [.. BadgeCatalog.All.Select(b => b.Code)];

    private static readonly TimeSpan BrasiliaOffset = TimeSpan.FromHours(-3);

    public static async Task UnlockAsync(IAppDbContext db, PushTriggers push, BadgeContext ctx, CancellationToken cancellationToken)
    {
        var owned = await db.StudentBadges.Where(sb => sb.StudentId == ctx.StudentId)
            .Select(sb => sb.BadgeId).ToListAsync(cancellationToken);
        var catalog = await db.Badges.Where(b => BadgeCatalogCodes.Contains(b.Code)).ToListAsync(cancellationToken);
        var pending = catalog.Where(b => !owned.Contains(b.Id)).ToDictionary(b => b.Code);
        if (pending.Count == 0)
        {
            return;
        }

        var earned = new List<string>();
        if (!ctx.TimedOut)
        {
            if (pending.ContainsKey(BadgeCatalog.AmigoDaNatureza) && ctx.Type == QuizType.Ambiental && ctx.IsCorrect
                && await AnswersAsync(db, ctx, QuizType.Ambiental, correctOnly: true, cancellationToken) + 1 >= AmbientalCorrectGoal)
            {
                earned.Add(BadgeCatalog.AmigoDaNatureza);
            }

            if (pending.ContainsKey(BadgeCatalog.CemPerguntas)
                && await AnswersAsync(db, ctx, null, correctOnly: false, cancellationToken) + 1 >= AnswersGoal)
            {
                earned.Add(BadgeCatalog.CemPerguntas);
            }

            if (pending.ContainsKey(BadgeCatalog.CurioDoMes) && await AllTypesInMonthAsync(db, ctx, cancellationToken))
            {
                earned.Add(BadgeCatalog.CurioDoMes);
            }

            if (pending.ContainsKey(BadgeCatalog.VisitouOAtelie) && ctx.Type == QuizType.Cultural)
            {
                earned.Add(BadgeCatalog.VisitouOAtelie);
            }

            if (pending.ContainsKey(BadgeCatalog.Nivel10) && LevelPolicy.LevelFor(ctx.XpAfter) >= LevelGoal)
            {
                earned.Add(BadgeCatalog.Nivel10);
            }
        }

        // Concluir a sessão é o que conta, mesmo que a última pergunta tenha esgotado o tempo.
        if (pending.ContainsKey(BadgeCatalog.LeitorDaLia) && ctx.Type == QuizType.Diversidade && ctx.SessionCompleted)
        {
            earned.Add(BadgeCatalog.LeitorDaLia);
        }

        foreach (var code in earned)
        {
            db.StudentBadges.Add(new StudentBadge(ctx.StudentId, pending[code].Id, ctx.Now));
            await push.BadgeAsync(ctx.StudentId, code, ctx.Now, cancellationToken);
        }
    }

    /// <summary>Respostas com alternativa já gravadas do aluno, opcionalmente só as certas de um tipo.</summary>
    private static async Task<int> AnswersAsync(
        IAppDbContext db, BadgeContext ctx, QuizType? type, bool correctOnly, CancellationToken ct) =>
        await (from a in db.QuizAnswers.AsNoTracking()
               join s in db.QuizSessions.AsNoTracking() on a.SessionId equals s.Id
               where s.StudentId == ctx.StudentId && a.OptionKey != null
                   && (!correctOnly || a.IsCorrect) && (type == null || s.QuizType == type)
               select a.Id).CountAsync(ct);

    private static async Task<bool> AllTypesInMonthAsync(IAppDbContext db, BadgeContext ctx, CancellationToken ct)
    {
        var local = ctx.Now.ToOffset(BrasiliaOffset);
        var start = new DateTimeOffset(local.Year, local.Month, 1, 0, 0, 0, BrasiliaOffset).ToUniversalTime();
        var end = new DateTimeOffset(local.Year, local.Month, 1, 0, 0, 0, BrasiliaOffset).AddMonths(1).ToUniversalTime();
        var types = await (from a in db.QuizAnswers.AsNoTracking()
                           join s in db.QuizSessions.AsNoTracking() on a.SessionId equals s.Id
                           where s.StudentId == ctx.StudentId && a.OptionKey != null && a.AnsweredAt >= start && a.AnsweredAt < end
                           select s.QuizType).Distinct().ToListAsync(ct);
        types.Add(ctx.Type);
        return Enum.GetValues<QuizType>().All(types.Contains);
    }
}
