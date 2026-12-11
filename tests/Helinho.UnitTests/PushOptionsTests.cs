using Helinho.Application.Abstractions;
using Helinho.Infrastructure.Fakes;
using Helinho.Infrastructure.Push;
using Microsoft.Extensions.Logging;

namespace Helinho.UnitTests;

/// <summary>Issue #452: opções Push, a porta Fake e a desligada (ADR-0010 §4.3 e §9). A subida é coberta em <c>PushProviderTests</c>.</summary>
public class PushOptionsTests
{
    private const string Key = "chave-privada-sintetica";
    private const string Email = "\"client_email\":\"envio@projeto-sintetico.iam.gserviceaccount.com\"";
    private const string ServiceAccount = "{\"type\":\"service_account\"," + Email + ",\"private_key\":\"" + Key + "\"}";

    [Theory]
    [InlineData("fake")]
    [InlineData("OFF")]
    [InlineData("fcm")]
    public void Provedor_conhecido_com_dados_completos_e_valido_sem_diferenciar_maiusculas(string provider) =>
        Assert.Empty(new PushOptions { Provider = provider, ProjectId = "projeto-sintetico", ServiceAccountJson = ServiceAccount }.Errors());

    [Theory]
    [InlineData("Apns", "projeto-sintetico", ServiceAccount, "Push:Provider")]
    [InlineData("Fcm", "", ServiceAccount, "Push:Fcm:ProjectId")]
    [InlineData("Fcm", "Projeto Sintetico", ServiceAccount, "Push:Fcm:ProjectId")]
    [InlineData("Fcm", "projeto-sintetico", "", "Push:Fcm:ServiceAccountJson")]
    [InlineData("Fcm", "projeto-sintetico", "{\"type\":\"service_account\",\"private_key\":\"" + Key, "Push:Fcm:ServiceAccountJson")]
    [InlineData("Fcm", "projeto-sintetico", "{\"type\":\"authorized_user\"," + Email + ",\"private_key\":\"" + Key + "\"}", "Push:Fcm:ServiceAccountJson")]
    [InlineData("Fcm", "projeto-sintetico", "{\"type\":\"service_account\",\"private_key\":\"" + Key + "\"}", "Push:Fcm:ServiceAccountJson")]
    [InlineData("Fcm", "projeto-sintetico", "{\"type\":\"service_account\"," + Email + "}", "Push:Fcm:ServiceAccountJson")]
    [InlineData("Fcm", "projeto-sintetico", "[\"" + Key + "\"]", "Push:Fcm:ServiceAccountJson")]
    public void Configuracao_invalida_nomeia_a_variavel_e_nunca_o_valor(string provider, string projectId, string json, string variable)
    {
        var options = new PushOptions { Provider = provider, ProjectId = projectId, ServiceAccountJson = json };

        var error = Assert.Single(options.Errors());

        Assert.StartsWith(variable, error, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, error + options, StringComparison.Ordinal);
        Assert.DoesNotContain("Apns", error, StringComparison.Ordinal);
        Assert.DoesNotContain("Projeto Sintetico", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fake_devolve_Sent_fake_e_nem_ele_nem_a_mensagem_mostram_token_ou_texto()
    {
        var logger = new CapturingLogger();
        var message = new PushMessage("token-sintetico", "android", "titulo-sintetico", "corpo-sintetico",
            new Dictionary<string, string> { ["tipo"] = "evento" }, "evento", DateTimeOffset.UnixEpoch);

        var sent = await new FakePushSender(logger).SendAsync(message, TestContext.Current.CancellationToken);
        var disabled = await new DisabledPushSender().SendAsync(message, TestContext.Current.CancellationToken);

        Assert.Equal(new PushSendResult.Sent("fake"), sent);
        Assert.Equal(new PushSendResult.AccountProblem(DisabledPushSender.Code), disabled);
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
