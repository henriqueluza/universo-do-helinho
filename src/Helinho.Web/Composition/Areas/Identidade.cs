using System.Net;
using System.Threading.RateLimiting;
using Helinho.Application.Identidade;
using Helinho.Infrastructure.DependencyInjection;
using Helinho.Infrastructure.Persistence;
using Helinho.Web.Api;
using Helinho.Web.Api.Auth;
using Helinho.Web.Panel;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;

namespace Helinho.Web.Composition;

/// <summary>Área Identidade: login da API (P1, P2, P4), sessão por token opaco, limites de taxa (T3, T12) e links de acesso.</summary>
public static class IdentidadeArea
{
    public const string LoginRateLimitPolicy = "api-login";
    public const string ForgotPasswordRateLimitPolicy = "api-forgot-password";
    public const string DefinirSenhaRateLimitPolicy = "definir-senha";

    /// <summary>Rota de <c>Pages/Conta/DefinirSenha</c> (a diretiva <c>@page</c> não aceita constante).</summary>
    public const string DefinirSenhaPath = "/conta/definir-senha";

    /// <summary>Página do tema que o 429 das duas páginas anônimas recebe (re-execução; o status 429 é preservado).</summary>
    public const string RecuperarSenhaPath = "/recuperar-senha";
    public const string LimiteExcedidoPath = "/conta/limite-excedido";

    /// <summary>Só as páginas anônimas de senha têm página própria de 429; <c>/api</c> segue sem corpo (contrato do jogo).</summary>
    private static bool UsaPaginaDeLimite(PathString path) =>
        path.StartsWithSegments(DefinirSenhaPath) || path.StartsWithSegments(RecuperarSenhaPath);

    public static IServiceCollection AddIdentidade(this IServiceCollection services)
    {
        services.AddApiLogin();
        // AddApiLogin (AddIdentityCore) volta a registrar a fábrica padrão e apagaria a claim de unidade do cookie do painel.
        services.AddScoped<IUserClaimsPrincipalFactory<AppUser>, UnitClaimsPrincipalFactory>();
        services.AddTokensDeLink();
        services.AddSingleton<LoginConcurrency>();
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = (context, _) =>
            {
                if (UsaPaginaDeLimite(context.HttpContext.Request.Path)
                    && context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var espera))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        ((int)Math.Ceiling(espera.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                return ValueTask.CompletedTask;
            };
            o.AddPolicy(LoginRateLimitPolicy, LoginLimitByIp);
            // P23: o mesmo limite do login, com contagem própria (pedir o e-mail não tira tentativas de login da escola).
            o.AddPolicy(ForgotPasswordRateLimitPolicy, LoginLimitByIp);
            // ADR-0003 §11.3: 10 envios a cada 15 minutos por IP. O GET só confere o link e não conta.
            o.AddPolicy(DefinirSenhaRateLimitPolicy, context => HttpMethods.IsPost(context.Request.Method)
                ? RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress ?? IPAddress.None,
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(15), QueueLimit = 0 })
                : RateLimitPartition.GetNoLimiter(IPAddress.None));
        });
        return services;
    }

    private static RateLimitPartition<IPAddress> LoginLimitByIp(HttpContext context)
    {
        var limits = context.RequestServices.GetRequiredService<ApiAuthOptions>();
        return RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress ?? IPAddress.None,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = limits.LoginRateLimit,
                Window = limits.LoginRateWindow,
                QueueLimit = 0,
            });
    }

    /// <summary>
    /// O limitador responde 429 sem corpo; nestas duas páginas a re-execução entrega a página do tema no lugar. Precisa vir
    /// antes do roteamento (a re-execução refaz o pipeline a partir dela), por isso o <c>UseRouting</c> explícito aqui:
    /// chame antes de qualquer outro <c>Use*</c>/<c>Map*</c>.
    /// </summary>
    public static WebApplication UsePaginaDeLimite(this WebApplication app)
    {
        // Primeiro do pipeline do app (dentro da página de exceção de Development): pega também o banco do Bearer (#482).
        app.UseMiddleware<TransientDatabaseFailure>();
        app.UseWhen(
            context => UsaPaginaDeLimite(context.Request.Path),
            branch => branch.UseStatusCodePagesWithReExecute(LimiteExcedidoPath, "?c={0}"));
        // A re-execução mantém o método original: um POST caía no antiforgery da página (400). Na página de limite vira GET.
        app.Use((context, next) =>
        {
            if (context.Request.Path.StartsWithSegments(LimiteExcedidoPath)
                && context.Features.Get<IStatusCodeReExecuteFeature>() is not null)
            {
                context.Request.Method = HttpMethods.Get;
            }

            return next(context);
        });
        app.UseRouting();
        return app;
    }

    public static WebApplication MapIdentidade(this WebApplication app)
    {
        // ADR-0003 §10.3: o token vai na URL da página. Toda resposta dela sai sem Referer e sem cache, inclusive o 400
        // do antiforgery e o 429 do limitador, que não chegam ao handler; por isso os cabeçalhos entram antes do limitador.
        app.Use((context, next) =>
        {
            if (context.Request.Path.StartsWithSegments(DefinirSenhaPath))
            {
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers.CacheControl = "no-store";
                    context.Response.Headers["Referrer-Policy"] = "no-referrer";
                    return Task.CompletedTask;
                });
            }

            return next(context);
        });
        app.UseRateLimiter();
        return app;
    }
}
