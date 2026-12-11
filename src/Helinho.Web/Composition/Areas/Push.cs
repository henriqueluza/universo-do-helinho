using Helinho.Application.Abstractions;
using Helinho.Infrastructure.Fakes;

namespace Helinho.Web.Composition;

/// <summary>
/// Área Push (ADR-0010 §4.3). Por enquanto só o provedor <c>Fake</c>; as opções <c>Push</c> e o provedor <c>Off</c>
/// chegam na parte 2 da fatia 3a (#460).
/// </summary>
public static class PushArea
{
    public static IServiceCollection AddPush(this IServiceCollection services)
    {
        services.AddSingleton<IPushSender, FakePushSender>();
        return services;
    }
}
