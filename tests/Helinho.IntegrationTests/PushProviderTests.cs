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
/// Issue #460 (parte 2 da #452): a área Push na subida (ADR-0010 §8.5 e §9). Um host real só (com <c>Off</c>), para não esgotar inotify no CI;
/// os outros provedores passam pela mesma composição (<c>AddPush</c>) e pelo mesmo <see cref="IStartupValidator"/> que o host roda.
/// </summary>
[Collection(PostgresCollection.Name)]
public class PushProviderTests(PostgresFixture postgres)
{
    private const string Key = "chave-privada-sintetica";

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

    [Theory]
    [InlineData("{\"type\":\"service_account\",\"client_email\":\"envio@example.org\",\"private_key\":\"" + Key + "\"}", 1)]
    [InlineData("{\"type\":\"authorized_user\",\"private_key\":\"" + Key + "\"}", 2)]
    public void Fcm_derruba_a_subida_ate_a_fatia_3b_sem_repetir_o_segredo(string json, int failures)
    {
        using var provider = Compose(("Push:Provider", "Fcm"), ("Push:Fcm:ProjectId", "projeto-sintetico"), ("Push:Fcm:ServiceAccountJson", json));

        var failure = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());

        Assert.Equal(failures, failure.Failures.Count());
        Assert.Equal(PushArea.FcmNotAvailable, failure.Failures.Last());
        Assert.DoesNotContain(Key, failure.Message, StringComparison.Ordinal);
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
        Assert.IsType<DisabledPushSender>(sender);
        Assert.IsType<PushSendResult.AccountProblem>(await sender.SendAsync(message, TestContext.Current.CancellationToken));
    }
}
