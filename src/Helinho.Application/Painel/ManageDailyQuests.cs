using Helinho.Application.Abstractions;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Application.Painel;

public sealed record QuestRow(Guid Id, string Title, int Target, int RewardXp, QuizType? QuizType, QuestKind Kind);

/// <summary>Missões diárias no painel: listar, cadastrar (no máximo três, P21) e editar.</summary>
public static class ManageDailyQuests
{
    public static async Task<IReadOnlyList<QuestRow>> ListAsync(IAppDbContext db, CancellationToken cancellationToken) =>
        await db.DailyQuests
            .OrderBy(q => q.Title)
            .Select(q => new QuestRow(q.Id, q.Title, q.Target, q.RewardXp, q.QuizType, q.Kind))
            .ToListAsync(cancellationToken);

    public static async Task<QuestRow?> FindAsync(IAppDbContext db, Guid id, CancellationToken cancellationToken) =>
        await db.DailyQuests
            .Where(q => q.Id == id)
            .Select(q => new QuestRow(q.Id, q.Title, q.Target, q.RewardXp, q.QuizType, q.Kind))
            .SingleOrDefaultAsync(cancellationToken);

    /// <returns>Falso se a missão não existe; <see cref="DomainException"/> se os valores forem inválidos.</returns>
    public static async Task<bool> UpdateAsync(
        IAppDbContext db, Guid id, string title, int target, int rewardXp, QuizType? quizType, QuestKind kind, CancellationToken cancellationToken)
    {
        var quest = await db.DailyQuests.SingleOrDefaultAsync(q => q.Id == id, cancellationToken);
        if (quest is null)
        {
            return false;
        }

        quest.Update(title, target, rewardXp, quizType, kind);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <returns>Falso se já há <see cref="DailyQuest.MaxCount"/> missões (P21); <see cref="DomainException"/> se os valores forem inválidos.</returns>
    public static async Task<bool> CreateAsync(
        IAppDbContext db, string title, int target, int rewardXp, QuizType? quizType, QuestKind kind, CancellationToken cancellationToken)
    {
        if (await db.DailyQuests.CountAsync(cancellationToken) >= DailyQuest.MaxCount)
        {
            return false;
        }

        var quest = new DailyQuest(title, target, rewardXp, quizType, kind);
        quest.Update(title, target, rewardXp, quizType, kind); // mesmas regras da edição (recompensa positiva)
        db.DailyQuests.Add(quest);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }
}
