namespace Helinho.Application.Abstractions;

/// <summary>
/// Apaga o que é do aluno fora das tabelas do domínio (LGPD, #373): a conta do Identity, com papéis, claims, logins e
/// tokens, e todos os trabalhos da fila que se referem ao aluno ou à conta. Roda dentro da transação de quem chama.
/// </summary>
public interface IStudentAccountEraser
{
    Task EraseAsync(Guid studentId, Guid userId, CancellationToken cancellationToken);
}
