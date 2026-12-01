using Helinho.Application.Abstractions;
using Helinho.Application.Painel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Helinho.Application.Identidade;

/// <summary>
/// "Esqueci a senha" do jogo (P23, ADR-0007 §3). Não devolve nada: quem chama responde sempre 204, exista o aluno ou não.
/// Com aluno aprovado e e-mail do responsável, enfileira o mesmo pedido do botão "Enviar acesso" do painel (ADR-0003 §11.4):
/// o tratador escolhe a troca de senha ou o primeiro acesso pelo estado da conta e confere a aprovação de novo ao enviar.
/// </summary>
public sealed partial class ForgotPasswordHandler(
    ILoginIdentityGateway identity, IAppDbContext db, StudentAccessRequests requests, TimeProvider time,
    ILogger<ForgotPasswordHandler> logger)
{
    private const int MaxFieldLength = 256; // o mesmo do login

    /// <summary>A resposta só sai depois deste tempo, contado do início: esconde a consulta e a inserção a mais do caso positivo.</summary>
    public static TimeSpan Floor { get; } = TimeSpan.FromMilliseconds(250);

    public async Task HandleAsync(string? username, CancellationToken cancellationToken)
    {
        var start = time.GetTimestamp();
        await StageIfEligibleAsync(username?.Trim(), cancellationToken);
        var remaining = Floor - time.GetElapsedTime(start);
        if (remaining > TimeSpan.Zero)
        {
            await Task.Delay(remaining, time, cancellationToken);
        }
    }

    private async Task StageIfEligibleAsync(string? username, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(username) || username.Length > MaxFieldLength
            || await identity.FindUserIdAsync(username, cancellationToken) is not { } userId)
        {
            return;
        }

        // Só aluno: administrador e master não têm ficha de aluno e usam /recuperar-senha do painel.
        var studentId = await db.Students.IgnoreQueryFilters().AsNoTracking() // ignora-filtro: pedido anônimo, sem escopo de unidade; a busca é pela conta já resolvida
            .Where(s => s.UserId == userId && s.GuardianApproved && s.GuardianEmail != null)
            .Select(s => (Guid?)s.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (studentId is not { } id)
        {
            return;
        }

        var staged = await requests.StageUnlessPendingAsync(id, cancellationToken);
        if (staged != StudentAccessRequest.Queued)
        {
            LogNotQueued(logger, id, staged);
            return;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Dois pedidos na mesma janela: o índice único recusou este porque o outro gravou. Um 500 denunciaria a conta.
            if ((await requests.HistoryAsync(id, cancellationToken)).LastStatus != DeliveryStatus.Queued)
            {
                throw;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Esqueci a senha do aluno {StudentId} não enfileirado: {Reason}.")]
    private static partial void LogNotQueued(ILogger logger, Guid studentId, StudentAccessRequest reason);
}
