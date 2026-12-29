using System.Globalization;
using Helinho.Application.Abstractions;
using Helinho.Application.Push;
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
                // Vazio vale o padrão da regra; valor que não é inteiro vira 0 e a validação recusa na subida.
                options.NoticeDailyLimit = configuration["Push:NoticeDailyLimit"] is not { Length: > 0 } limit ? CreateNotice.DailyLimit
                    : int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
            })
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<PushOptions>, PushOptionsValidator>();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<FakePushSender>();
        services.AddSingleton<DisabledPushSender>();
        // Singleton: a instância nomeada do FirebaseApp é criada uma vez e apagada quando o host para.
        services.AddSingleton<FcmPushSender>();
        services.AddSingleton<IPushAvailability, PushAvailability>();
        // Singleton, e não transitório: o escopo descarta o que uma fábrica transitória devolve, e o primeiro escopo fechado
        // apagava o FirebaseApp (todo envio seguinte dava ObjectDisposedException). As opções não mudam depois da subida.
        services.AddSingleton<IPushSender>(provider => provider.GetRequiredService<IOptionsMonitor<PushOptions>>().CurrentValue switch
        {
            { IsOff: true } => provider.GetRequiredService<DisabledPushSender>(),
            { UsesFcm: true } => provider.GetRequiredService<FcmPushSender>(),
            _ => provider.GetRequiredService<FakePushSender>(),
        });
        // Tratador da raia push.fanout: o trabalhador da fila o descobre por IJobHandler (ADR-0003 §6.6).
        services.AddScoped<IJobHandler, PushFanoutJob>();

        // Gatilhos que enfileiram na gravação da regra de negócio (ADR-0010 §5).
        services.AddScoped<PushTriggers>();

        // Tratador da raia push.deliver (ADR-0010 §8.1 e §8.2): entrega por aparelho pela porta escolhida acima.
        services.AddScoped<IJobHandler, PushDeliverJob>();

        // Relógio dos gatilhos 2 e 3 (§8.3): o trabalhador da fila roda uma volta por minuto, só com o push ligado.
        services.AddScoped<PushClock>();
        // Tela /Avisos (ADR-0010 §7): nome do autor de cada aviso.
        services.AddScoped<IAuthorNames, AuthorNames>();
        // Situação de cada aviso pela resposta do provedor, lida da fila (push.deliver).
        services.AddScoped<INoticeDeliveries, NoticeDeliveries>();
        return services;
    }

    private sealed class PushOptionsValidator : IValidateOptions<PushOptions>
    {
        public ValidateOptionsResult Validate(string? name, PushOptions options) =>
            options.Errors().ToList() is { Count: > 0 } errors
                ? ValidateOptionsResult.Fail(errors)
                : options.UsesFcm && !FcmPushSender.AcceptsCredential(options.ServiceAccountJson) // forma ok, chave quebrada
                ? ValidateOptionsResult.Fail(FcmCredentialUnusable)
                : ValidateOptionsResult.Success;
    }
}
