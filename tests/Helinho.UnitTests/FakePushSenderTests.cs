using Helinho.Application.Abstractions;
using Helinho.Infrastructure.Fakes;
using Microsoft.Extensions.Logging;

namespace Helinho.UnitTests;

/// <summary>Issue #452: a porta do push e o Fake (ADR-0010 §4.3).</summary>
public class FakePushSenderTests
{
    [Fact]
    public async Task Fake_devolve_Sent_fake_e_nem_ele_nem_a_mensagem_mostram_token_ou_texto()
    {
        var logger = new CapturingLogger();
        var message = new PushMessage("token-sintetico", "android", "titulo-sintetico", "corpo-sintetico",
            new Dictionary<string, string> { ["tipo"] = "evento" }, "evento", DateTimeOffset.UnixEpoch);

        var sent = await new FakePushSender(logger).SendAsync(message, TestContext.Current.CancellationToken);

        Assert.Equal(new PushSendResult.Sent("fake"), sent);
        Assert.Single(logger.Lines);
        var visible = string.Join('\n', logger.Lines) + message;
        Assert.All(["token-sintetico", "titulo-sintetico", "corpo-sintetico"], secret => Assert.DoesNotContain(secret, visible, StringComparison.Ordinal));
    }

    private sealed class CapturingLogger : ILogger<FakePushSender>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add($"{logLevel} {formatter(state, exception)} {exception}");
    }
}
