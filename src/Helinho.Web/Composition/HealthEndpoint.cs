using Helinho.Application.Abstractions;

namespace Helinho.Web.Composition;

public static partial class HealthEndpoint
{
    /// <summary>Teto da consulta ao banco em <c>/health/ready</c>: o healthcheck não pode ficar pendurado.</summary>
    public static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Por quanto tempo o resultado de uma sondagem é reaproveitado pelas chamadas seguintes.</summary>
    public static readonly TimeSpan ReadyCacheDuration = TimeSpan.FromSeconds(5);

    public static WebApplication MapHealth(this WebApplication app)
    {
        // Estado por aplicação (não estático): hospedeiros de teste no mesmo processo não compartilham o resultado.
        var probe = new ReadyProbe(app.Services.GetRequiredService<IServiceScopeFactory>(), app.Services.GetService<TimeProvider>() ?? TimeProvider.System, app.Logger);
        app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
        // Readiness: o banco responde? O corpo nunca leva detalhe da falha (exceção, connection string, host).
        app.MapGet("/health/ready", async (CancellationToken cancellationToken) =>
            await probe.IsReadyAsync(cancellationToken)
                ? Results.Ok(new { status = "ok" })
                : Results.Json(new { status = "unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable))
            .AllowAnonymous();
        return app;
    }

    /// <summary>
    /// Rota anônima: no máximo uma consulta ao banco em andamento por vez (as chamadas concorrentes aguardam a mesma) e
    /// o resultado vale por <see cref="ReadyCacheDuration"/>. Sem isso, um banco que aceita o TCP e não responde acumularia
    /// tentativas de conexão a cada chamada, cada uma viva até o <c>Timeout</c> da connection string.
    /// </summary>
    private sealed class ReadyProbe(IServiceScopeFactory scopes, TimeProvider time, ILogger logger)
    {
        private readonly object _gate = new();
        private Task<bool>? _inFlight;
        private bool _last;
        private long _lastAt;
        private bool _hasLast;

        public async Task<bool> IsReadyAsync(CancellationToken requestAborted)
        {
            Task<bool> attempt;
            lock (_gate)
            {
                if (_inFlight is not null)
                {
                    attempt = _inFlight;
                }
                else if (_hasLast && time.GetElapsedTime(_lastAt) < ReadyCacheDuration)
                {
                    return _last;
                }
                else
                {
                    attempt = _inFlight = RunAsync();
                }
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
            timeout.CancelAfter(ReadyTimeout);
            try
            {
                // O teto é de cada chamada: a tentativa compartilhada pode durar mais (até o Timeout da connection string).
                return await attempt.WaitAsync(timeout.Token);
            }
            catch (Exception ex)
            {
                // Tempo esgotado ou cliente desistiu: não está pronto. Só o tipo vai para o log (a mensagem pode citar o host).
                LogProbeFailed(logger, ex.GetType().Name);
                return false;
            }
        }

        /// <summary>Roda desacoplada da requisição que a iniciou (outras esperam por ela); o próprio teto a cancela.</summary>
        private async Task<bool> RunAsync()
        {
            await Task.Yield(); // nunca conclui dentro do lock de quem a iniciou
            var ok = false;
            try
            {
                using var timeout = new CancellationTokenSource(ReadyTimeout);
                ok = await ProbeAsync(scopes, timeout.Token);
            }
            catch (Exception ex)
            {
                LogProbeFailed(logger, ex.GetType().Name);
            }
            finally
            {
                lock (_gate)
                {
                    _last = ok;
                    _lastAt = time.GetTimestamp();
                    _hasLast = true;
                    _inFlight = null;
                }
            }

            return ok;
        }
    }

    /// <summary>Escopo próprio: o DbContext só é descartado quando a tentativa termina, mesmo que as chamadas já tenham desistido.</summary>
    private static async Task<bool> ProbeAsync(IServiceScopeFactory scopes, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        try
        {
            return await scope.ServiceProvider.GetRequiredService<IAppDbContext>().Database.CanConnectAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sondagem de /health/ready sem sucesso: {Tipo}")]
    private static partial void LogProbeFailed(ILogger logger, string tipo);
}
