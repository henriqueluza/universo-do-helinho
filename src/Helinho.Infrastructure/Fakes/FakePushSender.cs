using Helinho.Application.Abstractions;
using Microsoft.Extensions.Logging;

namespace Helinho.Infrastructure.Fakes;

/// <summary>Provedor <c>Fake</c> (padrão em desenvolvimento e teste): descarta a mensagem e não loga token nem texto.</summary>
public sealed partial class FakePushSender(ILogger<FakePushSender> logger) : IPushSender
{
    public Task<PushSendResult> SendAsync(PushMessage message, CancellationToken cancellationToken)
    {
        LogSent(logger);
        return Task.FromResult<PushSendResult>(new PushSendResult.Sent("fake"));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Push fake descartado.")]
    private static partial void LogSent(ILogger logger);
}
