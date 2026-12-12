using System.Text.Json;
using Helinho.Application.Contracts;
using Helinho.Application.Identidade;
using Helinho.Web.Composition;
using Microsoft.OpenApi;

namespace Helinho.Web.Api.Auth;

public static class AuthEndpoints
{
    public static RouteGroupBuilder MapAuthEndpoints(this RouteGroupBuilder api)
    {
        // POST /login é a única rota sem Authorization.
        api.MapPost("/login", LoginAsync)
            .AllowAnonymous()
            .RequireRateLimiting(IdentidadeArea.LoginRateLimitPolicy)
            .AddEndpointFilter(LoginConcurrency.FilterAsync)
            .Produces<LoginResponse>()
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized)
            .Produces<ErrorResponse>(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status429TooManyRequests)
            .Produces<ErrorResponse>(StatusCodes.Status503ServiceUnavailable);

        // P23: anônima como o login; sempre 204, exista a conta ou não.
        api.MapPost("/forgot-password", ForgotPasswordAsync)
            .AllowAnonymous()
            .RequireRateLimiting(IdentidadeArea.ForgotPasswordRateLimitPolicy)
            // Sem .Accepts: ele faria o roteamento responder 415 a outro Content-Type. O corpo só é descrito no OpenAPI.
            .AddOpenApiOperationTransformer(async (operation, context, ct) => operation.RequestBody = new OpenApiRequestBody
            {
                Content = new Dictionary<string, OpenApiMediaType>
                {
                    ["application/json"] = new() { Schema = await context.GetOrCreateSchemaAsync(typeof(ForgotPasswordRequest), null, ct) },
                },
            })
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status429TooManyRequests);

        api.MapPost("/logout", LogoutAsync)
            .Produces(StatusCodes.Status204NoContent)
            .Produces<ErrorResponse>(StatusCodes.Status401Unauthorized);
        return api;
    }

    private static async Task<IResult> LogoutAsync(
        HttpContext http, LogoutHandler handler, CancellationToken cancellationToken)
    {
        // O esquema Bearer já autenticou; o token vem do cabeçalho para revogar só esta sessão.
        const string prefix = "Bearer ";
        var header = http.Request.Headers.Authorization.ToString();
        var token = header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? header[prefix.Length..].Trim() : "";
        return token.Length > 0 && await handler.HandleAsync(token, cancellationToken)
            ? Results.NoContent()
            : Results.Json(ApiErrors.CreateTokenExpired(), statusCode: StatusCodes.Status401Unauthorized);
    }

    private static async Task<IResult> ForgotPasswordAsync(
        HttpRequest request, ForgotPasswordHandler handler, CancellationToken cancellationToken)
    {
        // Corpo lido à mão: JSON inválido ou outro Content-Type também respondem 204, não 400/415 do binding.
        ForgotPasswordRequest? body = null;
        if (request.HasJsonContentType())
        {
            try
            {
                body = await request.ReadFromJsonAsync<ForgotPasswordRequest>(cancellationToken);
            }
            catch (JsonException)
            {
            }
        }

        await handler.HandleAsync(body?.Username, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> LoginAsync(
        LoginRequest? request, LoginHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(request ?? new LoginRequest("", ""), cancellationToken);
        return result.Status switch
        {
            LoginStatus.Success => Results.Ok(result.Response),
            LoginStatus.Forbidden => Results.Json(ApiErrors.CreateForbidden(), statusCode: StatusCodes.Status403Forbidden),
            _ => Results.Json(ApiErrors.CreateInvalidCredentials(), statusCode: StatusCodes.Status401Unauthorized),
        };
    }
}
