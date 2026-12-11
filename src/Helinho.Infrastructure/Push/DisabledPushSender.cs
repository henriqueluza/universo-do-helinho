using Helinho.Application.Abstractions;

namespace Helinho.Infrastructure.Push;

/// <summary>
/// O que a porta resolve com <c>Push:Provider=Off</c> (ADR-0010 §8.5): não monta requisição nem toca a rede. Devolve
/// <see cref="PushSendResult.AccountProblem"/>, que suspende a raia sem apagar token nem gastar tentativa, para o caso de
/// sobrar entrega na fila de antes do desligamento.
/// </summary>
public sealed class DisabledPushSender : IPushSender
{
    public const string Code = "push_disabled";

    public Task<PushSendResult> SendAsync(PushMessage message, CancellationToken cancellationToken) =>
        Task.FromResult<PushSendResult>(new PushSendResult.AccountProblem(Code));
}
