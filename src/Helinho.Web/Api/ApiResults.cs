using Helinho.Application.Contracts;

namespace Helinho.Web.Api;

public static class ApiResults
{
    /// <summary>Resposta padrão das rotas ainda sem lógica: 501 com o corpo de erro do contrato.</summary>
    public static IResult NotImplemented() =>
        Results.Json(ApiErrors.CreateNotImplemented(), statusCode: StatusCodes.Status501NotImplemented);

    /// <summary>Servidor sem vaga (fila de login cheia ou banco indisponível): 503 no corpo P4, com <c>Retry-After</c> (#482).</summary>
    public static IResult ServiceUnavailable(HttpContext http)
    {
        http.Response.Headers.RetryAfter = "5";
        return Results.Json(ApiErrors.CreateServiceUnavailable(), statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}
