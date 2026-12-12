using System.Threading.RateLimiting;
using Helinho.Application.Identidade;

namespace Helinho.Web.Api.Auth;

/// <summary>
/// Teto de logins simultâneos (#482): numa rajada, cada login segurava conexão do banco esperando CPU para o hash, e o pool
/// esgotava (HTTP 500). Roda como filtro do endpoint, depois do limite por IP, para um IP acima da cota não ocupar a fila.
/// </summary>
public sealed class LoginConcurrency(ApiAuthOptions options) : IDisposable
{
    private readonly ConcurrencyLimiter _limiter = new(new ConcurrencyLimiterOptions
    {
        PermitLimit = options.LoginConcurrencyLimit,
        QueueLimit = options.LoginQueueLimit,
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
    });

    public static async ValueTask<object?> FilterAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var limiter = http.RequestServices.GetRequiredService<LoginConcurrency>()._limiter;
        using var lease = await limiter.AcquireAsync(1, http.RequestAborted);
        return lease.IsAcquired ? await next(context) : ApiResults.ServiceUnavailable(http);
    }

    public void Dispose() => _limiter.Dispose();
}
