using Helinho.Application.Abstractions;
using Helinho.Infrastructure.Push;

namespace Helinho.UnitTests;

/// <summary>Issue #460 (parte 2 da #452): opções Push e a porta desligada (ADR-0010 §4.3 e §9). A subida é coberta em <c>PushProviderTests</c>.</summary>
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
    public async Task Desligado_devolve_AccountProblem_sem_enviar()
    {
        var message = new PushMessage("token-sintetico", "ios", "titulo", "corpo", new Dictionary<string, string>(), "evento", DateTimeOffset.UnixEpoch);

        var result = await new DisabledPushSender().SendAsync(message, TestContext.Current.CancellationToken);

        Assert.Equal(new PushSendResult.AccountProblem(DisabledPushSender.Code), result);
    }
}
