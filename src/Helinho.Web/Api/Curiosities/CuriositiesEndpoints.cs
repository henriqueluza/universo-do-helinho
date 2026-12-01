using Helinho.Application.Abstractions;
using Helinho.Application.Contracts;
using Helinho.Application.Curiosities;

namespace Helinho.Web.Api.Curiosities;

public static class CuriositiesEndpoints
{
    public static RouteGroupBuilder MapCuriositiesEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/curiosities", async (IAppDbContext db, CancellationToken ct) =>
                Results.Ok(await GetCuriosities.HandleAsync(db, ct)))
            .Produces<CuriositiesResponse>();
        return api;
    }
}
