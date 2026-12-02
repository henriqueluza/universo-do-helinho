using Helinho.Application.Abstractions;
using Helinho.Domain;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Application.Painel;

public enum DeleteStudentOutcome
{
    /// <summary>Não existe ou é de outra unidade: a tela responde 404 nos dois casos.</summary>
    NotFound,

    /// <summary>A matrícula digitada não confere; nada foi apagado.</summary>
    EnrollmentMismatch,

    Deleted,
}

/// <summary>O que a confirmação mostra: nome e matrícula, os mesmos dados da lista de alunos.</summary>
public sealed record StudentToDelete(string FullName, string Enrollment);

/// <summary>
/// Exclusão do aluno e de tudo o que é dele (LGPD, ADR-0007, #373), por administrador da unidade (filtro global de
/// <c>Student</c>) ou master. Tudo numa transação: ou some tudo, ou nada.
/// </summary>
public static class DeleteStudent
{
    public static async Task<StudentToDelete?> LoadAsync(IAppDbContext db, ICurrentUser user, Guid id, CancellationToken cancellationToken) =>
        CanDelete(user)
            ? await db.Students.Where(s => s.Id == id)
                .Select(s => new StudentToDelete(s.FullName, s.Enrollment))
                .SingleOrDefaultAsync(cancellationToken)
            : null;

    public static async Task<DeleteStudentOutcome> HandleAsync(
        IAppDbContext db, ICurrentUser user, IStudentAccountEraser accounts, Guid id, string? typedEnrollment, CancellationToken cancellationToken)
    {
        if (!CanDelete(user))
        {
            return DeleteStudentOutcome.NotFound;
        }

        // Mesma chave da edição: uma gravação em curso no aluno termina antes de ele ser apagado.
        await using var transaction = await db.BeginLockedTransactionAsync($"student:{id}", cancellationToken);
        var student = await db.Students.Where(s => s.Id == id)
            .Select(s => new { s.UserId, s.Enrollment })
            .SingleOrDefaultAsync(cancellationToken);
        if (student is null)
        {
            return DeleteStudentOutcome.NotFound;
        }

        if (!string.Equals(typedEnrollment?.Trim(), student.Enrollment, StringComparison.Ordinal))
        {
            return DeleteStudentOutcome.EnrollmentMismatch;
        }

        // Explícito por tabela, sem depender da cascata do banco: o teste confere tabela a tabela.
        await db.QuizAnswers.Where(a => db.QuizSessions.Any(q => q.Id == a.SessionId && q.StudentId == id)).ExecuteDeleteAsync(cancellationToken);
        await db.QuizSessions.Where(q => q.StudentId == id).ExecuteDeleteAsync(cancellationToken);
        await db.QuestProgress.Where(p => p.StudentId == id).ExecuteDeleteAsync(cancellationToken);
        await db.StudentBadges.Where(b => b.StudentId == id).ExecuteDeleteAsync(cancellationToken);
        await db.InventoryItems.Where(i => i.StudentId == id).ExecuteDeleteAsync(cancellationToken);
        await db.PushTokens.Where(t => t.UserId == student.UserId).ExecuteDeleteAsync(cancellationToken);
        // Sem a sessão, o próximo pedido do jogo com o token responde 401 token_expired.
        await db.ApiSessions.Where(s => s.UserId == student.UserId).ExecuteDeleteAsync(cancellationToken);
        await db.Students.Where(s => s.Id == id).ExecuteDeleteAsync(cancellationToken);
        await accounts.EraseAsync(id, student.UserId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return DeleteStudentOutcome.Deleted;
    }

    private static bool CanDelete(ICurrentUser user) => user.IsInRole(RoleNames.Master) || user.IsInRole(RoleNames.Admin);
}
