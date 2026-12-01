using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Helinho.Infrastructure.Seeding;
using Helinho.UnitTests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Helinho.IntegrationTests;

/// <summary>GET /api/curiosities (P20): contrato, limite de 10, sorteio, inativas e lista vazia.</summary>
[Collection(PostgresCollection.Name)]
public class CuriositiesTests(PostgresFixture postgres)
{
    private static readonly string[] Types = ["ambiental", "conhecimento", "esportivo", "cultural", "diversidade"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Devolve_objeto_na_raiz_com_ate_10_ativas_e_ignora_inativas()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var web = factory.WithTestSessions();
        await ResetAsync(web, active: 15, inactive: 3);
        using var client = web.CreateStudentClient(Guid.NewGuid());

        var response = await client.GetAsync("/api/curiosities", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync(Ct);
        Assert.Empty(JsonUtilityContract.Verify(json));
        var body = JsonSerializer.Deserialize<JsonElement>(json);
        Assert.Equal(["curiosities"], body.EnumerateObject().Select(p => p.Name));
        var items = body.GetProperty("curiosities").EnumerateArray().ToList();
        Assert.Equal(10, items.Count);
        Assert.All(items, i =>
        {
            Assert.Equal(["id", "quiz_type", "text"], i.EnumerateObject().Select(p => p.Name));
            Assert.StartsWith("cur-ativa-", i.GetProperty("id").GetString());
            Assert.Contains(i.GetProperty("quiz_type").GetString(), Types);
        });
        Assert.Equal(10, items.Select(i => i.GetProperty("id").GetString()).Distinct().Count());
    }

    [Fact]
    public async Task Chamadas_seguidas_variam_ordem_ou_conjunto()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var web = factory.WithTestSessions();
        await ResetAsync(web, active: 30, inactive: 0);
        using var client = web.CreateStudentClient(Guid.NewGuid());

        var calls = new HashSet<string>();
        for (var i = 0; i < 5; i++)
        {
            var body = await client.GetFromJsonAsync<JsonElement>("/api/curiosities", Ct);
            calls.Add(string.Join(',', body.GetProperty("curiosities").EnumerateArray().Select(c => c.GetProperty("id").GetString())));
        }

        Assert.True(calls.Count > 1); // 5 sorteios idênticos de 10 entre 30: chance ~ (1/30!/20!)^4, desprezível
    }

    [Fact]
    public async Task Sem_curiosidade_ativa_responde_200_com_lista_vazia()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var web = factory.WithTestSessions();
        await ResetAsync(web, active: 0, inactive: 2);
        using var client = web.CreateStudentClient(Guid.NewGuid());

        var response = await client.GetAsync("/api/curiosities", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("""{"curiosities":[]}""", (await response.Content.ReadAsStringAsync(Ct)).Replace(" ", ""));
    }

    [Fact]
    public async Task Sem_token_responde_401()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        using var anonymous = factory.WithTestSessions().CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/curiosities", Ct)).StatusCode);
    }

    [Fact]
    public async Task Seed_traz_ao_menos_duas_curiosidades_ativas_por_tipo()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var web = factory.WithTestSessions();
        await using var scope = web.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync(Ct);
        await db.Curiosities.ExecuteDeleteAsync(Ct);

        var seeder = scope.ServiceProvider.GetServices<Helinho.Application.Abstractions.ISeeder>().OfType<ContentSeeder>().Single();
        await seeder.SeedAsync(Ct);
        await seeder.SeedAsync(Ct); // idempotente

        var perType = await db.Curiosities.Where(c => c.IsActive).GroupBy(c => c.QuizType)
            .Select(g => new { g.Key, N = g.Count() }).ToListAsync(Ct);
        Assert.Equal(Enum.GetValues<QuizType>().Length, perType.Count);
        Assert.All(perType, p => Assert.True(p.N >= 2));
    }

    private static async Task ResetAsync(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> web, int active, int inactive)
    {
        await using var scope = web.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync(Ct);
        await db.Curiosities.ExecuteDeleteAsync(Ct);
        var types = Enum.GetValues<QuizType>();
        for (var i = 0; i < active; i++)
        {
            db.Curiosities.Add(new Curiosity($"cur-ativa-{i:000}", types[i % types.Length], $"Curiosidade fictícia {i}", true));
        }

        for (var i = 0; i < inactive; i++)
        {
            db.Curiosities.Add(new Curiosity($"cur-inativa-{i:000}", types[i % types.Length], $"Inativa fictícia {i}", false));
        }

        await db.SaveChangesAsync(Ct);
    }
}
