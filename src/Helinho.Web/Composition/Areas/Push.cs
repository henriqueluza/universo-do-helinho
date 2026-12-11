using Helinho.Application.Abstractions;
using Helinho.Infrastructure.Fakes;
using Helinho.Infrastructure.Push;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Helinho.Web.Composition;

/// <summary>
/// Área Push (ADR-0010 §4.3, §8.5 e §9): opções validadas na subida, a porta escolhida pelo provedor e o sinal
/// <see cref="IPushAvailability"/> que gatilhos, relógio e tela consultam.
/// </summary>
public static class PushArea
{
    /// <summary>O JSON tem a forma de conta de serviço, mas o SDK não consegue montar a credencial (chave privada inválida).</summary>
    public const string FcmCredentialUnusable =
        "Push:Fcm:ServiceAccountJson não forma uma credencial de conta de serviço utilizável (confira a private_key).";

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

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<FakePushSender>();
        services.AddSingleton<DisabledPushSender>();
        // Singleton: a instância nomeada do FirebaseApp é criada uma vez e apagada quando o host para.
        services.AddSingleton<FcmPushSender>();
        services.AddSingleton<IPushAvailability, PushAvailability>();
        // Transitório, como e-mail e IA. IOptionsMonitor é a mesma instância que o ValidateOnStart já validou.
        services.AddTransient<IPushSender>(provider => provider.GetRequiredService<IOptionsMonitor<PushOptions>>().CurrentValue switch
        {
            { IsOff: true } => provider.GetRequiredService<DisabledPushSender>(),
            { UsesFcm: true } => provider.GetRequiredService<FcmPushSender>(),
            _ => provider.GetRequiredService<FakePushSender>(),
        });
        return services;
    }

    private sealed class PushOptionsValidator : IValidateOptions<PushOptions>
    {
        public ValidateOptionsResult Validate(string? name, PushOptions options)
        {
            var errors = options.Errors().ToList();
            // A credencial só é montada quando a forma do JSON já passou: o SDK recusa outro tipo e chave quebrada.
            if (errors.Count == 0 && options.UsesFcm && !FcmPushSender.AcceptsCredential(options.ServiceAccountJson))
            {
                errors.Add(FcmCredentialUnusable);
            }

            return errors.Count > 0 ? ValidateOptionsResult.Fail(errors) : ValidateOptionsResult.Success;
        }
    }
}
