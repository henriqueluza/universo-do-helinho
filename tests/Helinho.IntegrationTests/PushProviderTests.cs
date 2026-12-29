using Helinho.Application.Abstractions;
using Helinho.Infrastructure.Fakes;
using Helinho.Infrastructure.Push;
using Helinho.Web.Composition;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Helinho.IntegrationTests;

/// <summary>
/// Issues #460 (parte 2 da #452) e #453: a área Push na subida (ADR-0010 §8.5 e §9). Um host real só (com <c>Off</c>), para não esgotar inotify no CI;
/// os outros provedores passam pela mesma composição (<c>AddPush</c>) e pelo mesmo <see cref="IStartupValidator"/> que o host roda.
/// </summary>
[Collection(PostgresCollection.Name)]
public class PushProviderTests(PostgresFixture postgres)
{
    private const string Key = "chave-privada-sintetica";
    private const string NotServiceAccount = "Push:Fcm:ServiceAccountJson é obrigatório com Push:Provider=Fcm e precisa ser o JSON de uma conta de serviço (type service_account, com client_email e private_key).";

    private static ServiceProvider Compose(params (string Key, string Value)[] settings) =>
        new ServiceCollection().AddLogging()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder()
                .AddInMemoryCollection(settings.Select(s => KeyValuePair.Create(s.Key, (string?)s.Value))).Build())
            .AddPush().BuildServiceProvider();

    [Fact]
    public void Sem_a_variavel_ou_vazia_o_padrao_e_Fake_com_o_push_ligado()
    {
        foreach (var provider in new[] { Compose(), Compose(("Push:Provider", "")), Compose(("Push:Provider", "fake")) })
        {
            using (provider)
            {
                provider.GetRequiredService<IStartupValidator>().Validate();
                Assert.IsType<FakePushSender>(provider.GetRequiredService<IPushSender>());
                Assert.True(provider.GetRequiredService<IPushAvailability>().IsEnabled);
            }
        }
    }

    [Fact]
    public void Fcm_com_conta_de_servico_valida_sobe_e_a_porta_e_o_adaptador_do_FCM()
    {
        using var provider = Compose(("Push:Provider", "Fcm"), ("Push:Fcm:ProjectId", "projeto-sintetico"), ("Push:Fcm:ServiceAccountJson", SyntheticServiceAccount()));

        provider.GetRequiredService<IStartupValidator>().Validate();

        Assert.IsType<FcmPushSender>(provider.GetRequiredService<IPushSender>());
        Assert.Same(provider.GetRequiredService<IPushSender>(), provider.GetRequiredService<IPushSender>());
        Assert.True(provider.GetRequiredService<IPushAvailability>().IsEnabled);
    }

    [Fact]
    public void Fcm_continua_vivo_depois_que_um_escopo_que_resolveu_os_tratadores_fecha()
    {
        using var provider = Compose(("Push:Provider", "Fcm"), ("Push:Fcm:ProjectId", "projeto-sintetico"), ("Push:Fcm:ServiceAccountJson", SyntheticServiceAccount()));

        // O trabalhador da fila faz isto na subida e a cada item: resolve a porta num escopo e o fecha.
        using (var scope = provider.CreateScope())
        {
            Assert.IsType<FcmPushSender>(scope.ServiceProvider.GetRequiredService<IPushSender>());
        }

        Assert.NotNull(FirebaseAdmin.FirebaseApp.GetInstance(FcmPushSender.AppName));
        using var later = provider.CreateScope();
        Assert.Same(provider.GetRequiredService<FcmPushSender>(), later.ServiceProvider.GetRequiredService<IPushSender>());
    }

    [Theory]
    [InlineData("{\"type\":\"service_account\",\"client_email\":\"envio@example.org\",\"private_key\":\"" + Key + "\"}", PushArea.FcmCredentialUnusable)]
    [InlineData("{\"type\":\"authorized_user\",\"private_key\":\"" + Key + "\"}", NotServiceAccount)]
    public void Fcm_com_credencial_inutilizavel_derruba_a_subida_sem_repetir_o_segredo(string json, string expected)
    {
        using var provider = Compose(("Push:Provider", "Fcm"), ("Push:Fcm:ProjectId", "projeto-sintetico"), ("Push:Fcm:ServiceAccountJson", json));

        var failure = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());

        var message = Assert.Single(failure.Failures);
        Assert.Equal(expected, message);
        Assert.StartsWith("Push:Fcm:ServiceAccountJson", message, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, failure.Message, StringComparison.Ordinal);
    }

    /// <summary>Chave RSA gerada na hora: a credencial é montada de verdade, sem chave no repositório.</summary>
    private static string SyntheticServiceAccount() => System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string>
    {
        ["type"] = "service_account",
        ["private_key"] = System.Security.Cryptography.RSA.Create(2048).ExportPkcs8PrivateKeyPem(),
        ["client_email"] = "envio@projeto-sintetico.iam.gserviceaccount.com",
        ["token_uri"] = "https://oauth2.googleapis.com/token",
    });

    [Fact]
    public void Limite_de_avisos_e_2_por_padrao_e_o_ambiente_pode_mudar()
    {
        using var standard = Compose(("Push:NoticeDailyLimit", ""));
        using var raised = Compose(("Push:NoticeDailyLimit", "100"));

        raised.GetRequiredService<IStartupValidator>().Validate();

        Assert.Equal(2, standard.GetRequiredService<IPushAvailability>().NoticeDailyLimit);
        Assert.Equal(100, raised.GetRequiredService<IPushAvailability>().NoticeDailyLimit);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("101")]
    [InlineData("-1")]
    [InlineData("muitos")]
    public void Limite_de_avisos_fora_de_1_a_100_derruba_a_subida(string value)
    {
        using var provider = Compose(("Push:NoticeDailyLimit", value));

        var failure = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());

        Assert.StartsWith("Push:NoticeDailyLimit", Assert.Single(failure.Failures), StringComparison.Ordinal);
    }

    [Fact]
    public void Provedor_desconhecido_derruba_a_subida()
    {
        using var provider = Compose(("Push:Provider", "Apns"));

        var failure = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());

        Assert.StartsWith("Push:Provider", Assert.Single(failure.Failures), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Com_Off_o_host_sobe_com_o_push_desligado_e_a_porta_nao_envia()
    {
        await using var factory = new HelinhoWebFactory(postgres).WithWebHostBuilder(b => b.UseSetting("Push:Provider", "Off"));
        using var scope = factory.Services.CreateScope();

        var sender = scope.ServiceProvider.GetRequiredService<IPushSender>();
        var message = new PushMessage("token-sintetico", "ios", "titulo", "corpo", new Dictionary<string, string>(), "evento", DateTimeOffset.UnixEpoch);

        Assert.False(scope.ServiceProvider.GetRequiredService<IPushAvailability>().IsEnabled);
        Assert.Equal("Warning", factory.Services.GetRequiredService<IConfiguration>()["Logging:LogLevel:System.Net.Http.HttpClient"]); // #453
        Assert.IsType<DisabledPushSender>(sender);
        Assert.IsType<PushSendResult.AccountProblem>(await sender.SendAsync(message, TestContext.Current.CancellationToken));
    }
}
