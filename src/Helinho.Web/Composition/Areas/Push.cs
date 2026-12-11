using Helinho.Application.Abstractions;
using Helinho.Application.Push;
using Helinho.Infrastructure.Fakes;
using Helinho.Infrastructure.Push;
using Microsoft.Extensions.Options;

namespace Helinho.Web.Composition;

/// <summary>
/// Área Push (ADR-0010 §4.3, §8.5 e §9): opções validadas na subida, a porta escolhida pelo provedor e o sinal
/// <see cref="IPushAvailability"/> que gatilhos, relógio e tela consultam.
/// </summary>
public static class PushArea
{
    /// <summary>Até a fatia 3b trazer o adaptador, <c>Fcm</c> derruba a subida em vez de cair no Fake sem aviso.</summary>
    public const string FcmNotAvailable =
        "Push:Provider=Fcm ainda não é aceito nesta versão: o adaptador do FCM entra na fatia 3b do ADR-0010. Use Fake ou Off.";

    public static IServiceCollection AddPush(this IServiceCollection services)
    {
        services.AddOptions<PushOptions>()
            .Configure<IConfiguration>((options, configuration) =>
            {
                // Lido à mão, como e-mail e IA. Variável vazia vale como ausente: o padrão é Fake.
                options.Provider = configuration["Push:Provider"] is { Length: > 0 } provider ? provider : PushOptions.Fake;
                options.ProjectId = configuration["Push:Fcm:ProjectId"] ?? "";
                options.ServiceAccountJson = configuration["Push:Fcm:ServiceAccountJson"] ?? "";
            })
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<PushOptions>, PushOptionsValidator>();

        services.AddSingleton<FakePushSender>();
        services.AddSingleton<DisabledPushSender>();
        services.AddSingleton<IPushAvailability, PushAvailability>();
        // Transitório, como e-mail e IA: o adaptador do FCM entra aqui sem mudar o tempo de vida da porta.
        // IOptionsMonitor é a mesma instância que o ValidateOnStart já validou.
        services.AddTransient<IPushSender>(provider =>
            provider.GetRequiredService<IOptionsMonitor<PushOptions>>().CurrentValue.IsOff
                ? provider.GetRequiredService<DisabledPushSender>()
                : provider.GetRequiredService<FakePushSender>());
        // Tratador da raia push.fanout: o trabalhador da fila o descobre por IJobHandler (ADR-0003 §6.6).
        services.AddScoped<IJobHandler, PushFanoutJob>();

        // Tratador da raia push.deliver (ADR-0010 §8.1 e §8.2): entrega por aparelho pela porta escolhida acima.
        services.AddScoped<IJobHandler, PushDeliverJob>();
        return services;
    }

    private sealed class PushOptionsValidator : IValidateOptions<PushOptions>
    {
        public ValidateOptionsResult Validate(string? name, PushOptions options) =>
            options.Errors().Concat(options.UsesFcm ? [FcmNotAvailable] : []).ToList() is { Count: > 0 } errors
                ? ValidateOptionsResult.Fail(errors)
                : ValidateOptionsResult.Success;
    }
}
