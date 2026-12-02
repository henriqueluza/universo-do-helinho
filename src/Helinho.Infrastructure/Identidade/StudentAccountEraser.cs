using Helinho.Application.Abstractions;
using Helinho.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Infrastructure.Identidade;

/// <summary>Conta do aluno e trabalhos da fila (ADR-0003 §5.1: <c>SubjectId</c> é o aluno ou a conta, sem chave estrangeira).</summary>
public sealed class StudentAccountEraser(AppDbContext db) : IStudentAccountEraser
{
    public async Task EraseAsync(Guid studentId, Guid userId, CancellationToken cancellationToken)
    {
        // Todos os estados: pendente não sai mais; em processamento perde a posse (lease_lost) ao gravar; o histórico também é do aluno.
        await db.QueueJobs.Where(j => j.SubjectId == studentId || j.SubjectId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.UserTokens.Where(t => t.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.UserLogins.Where(l => l.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.UserClaims.Where(c => c.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.UserRoles.Where(r => r.UserId == userId).ExecuteDeleteAsync(cancellationToken);
        await db.Users.Where(u => u.Id == userId).ExecuteDeleteAsync(cancellationToken);
    }
}
