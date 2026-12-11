using System.Data.Common;

namespace Helinho.Web.Api;

/// <summary>
/// Falha transitória do banco (pool esgotado, timeout, conexão caída) em qualquer rota vira 503 no corpo P4, sem stack trace
/// nem texto do driver (#482). O log leva a classe do erro e o endpoint, nunca corpo nem cabeçalhos do pedido.
/// </summary>
public sealed partial class TransientDatabaseFailure(RequestDelegate next, ILogger<TransientDatabaseFailure> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (Exception ex) when (IsTransient(ex) && !context.Response.HasStarted)
        {
            LogBancoIndisponivel(logger, ex, ex.GetType().Name, context.GetEndpoint()?.DisplayName);
            context.Response.Clear();
            await ApiResults.ServiceUnavailable(context).ExecuteAsync(context);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Banco indisponível ({ErrorClass}) em {Endpoint}: respondido 503.")]
    private static partial void LogBancoIndisponivel(ILogger logger, Exception exception, string errorClass, string? endpoint);

    private static bool IsTransient(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is DbException { IsTransient: true })
            {
                return true;
            }
        }

        return false;
    }
}
