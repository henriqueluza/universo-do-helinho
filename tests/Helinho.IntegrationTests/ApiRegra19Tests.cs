using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Helinho.Infrastructure.Seeding;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Helinho.IntegrationTests;

/// <summary>
/// Regra 1.9 do contrato (P17): sucesso com dado é 200 com objeto JSON na raiz; sucesso sem dado é 204 sem corpo.
/// Percorre o caminho feliz de todas as rotas de /api com sessão real e compara a lista com os endpoints mapeados.
/// </summary>
[Collection(PostgresCollection.Name)]
public class ApiRegra19Tests(PostgresFixture postgres)
{
    private const string Password = "Senha-Sintetica-1";
    private static readonly DateOnly Birth = new(2016, 5, 5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Todas_as_rotas_de_api_respondem_200_com_objeto_ou_204_sem_corpo()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        string username;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            await sp.GetRequiredService<DatabaseSeeder>().RunAsync(Ct);
            username = await SeedStudentAsync(sp);
        }

        using var client = factory.CreateClient();
        var login = await client.PostAsJsonAsync("/api/login", new { username, password = Password }, Ct);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("token").GetString()!;
        using var auth = factory.CreateClient();
        auth.DefaultRequestHeaders.Authorization = new("Bearer", token);

        var question = await auth.GetFromJsonAsync<JsonElement>("/api/quiz/random?quiz_type=ambiental", Ct);
        var questionId = question.GetProperty("question_id").GetString()!;
        var optionId = question.GetProperty("options")[0].GetProperty("id").GetString()!;

        var calls = new List<(string Key, HttpClient Client, HttpRequestMessage Request)>();
        void Add(HttpClient c, HttpMethod m, string pattern, string url, object? body = null)
        {
            var request = new HttpRequestMessage(m, url);
            if (body is not null)
            {
                request.Content = JsonContent.Create(body);
            }

            calls.Add(($"{m.Method} {pattern}", c, request));
        }

        Add(auth, HttpMethod.Get, "/api/profile", "/api/profile");
        Add(auth, HttpMethod.Get, "/api/live-event", "/api/live-event");
        Add(auth, HttpMethod.Get, "/api/quizzes/progress", "/api/quizzes/progress");
        Add(auth, HttpMethod.Get, "/api/quiz/random", "/api/quiz/random?quiz_type=ambiental");
        Add(auth, HttpMethod.Post, "/api/quiz/{question_id}/answer", $"/api/quiz/{questionId}/answer", new { option_id = optionId });
        Add(auth, HttpMethod.Get, "/api/quests/daily", "/api/quests/daily");
        Add(auth, HttpMethod.Get, "/api/quests/daily-bonus", "/api/quests/daily-bonus");
        Add(auth, HttpMethod.Get, "/api/user/stats", "/api/user/stats");
        Add(auth, HttpMethod.Get, "/api/user/badges", "/api/user/badges");
        Add(auth, HttpMethod.Get, "/api/user/inventory", "/api/user/inventory");
        Add(auth, HttpMethod.Post, "/api/user/inventory", "/api/user/inventory", new { selected = Array.Empty<object>() });
        Add(auth, HttpMethod.Post, "/api/devices/push-token", "/api/devices/push-token", new { token = "tok-" + Guid.NewGuid(), platform = "android" });
        Add(auth, HttpMethod.Get, "/api/curiosities", "/api/curiosities");
        Add(client, HttpMethod.Post, "/api/forgot-password", "/api/forgot-password", new { username = "nao-existe" });
        Add(client, HttpMethod.Post, "/api/login", "/api/login", new { username, password = Password });
        Add(auth, HttpMethod.Post, "/api/logout", "/api/logout"); // por último: revoga o token

        // Rota nova sem caso aqui faz o teste falhar (e caso sem rota mapeada também).
        var mapped = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } t && t.StartsWith("/api/", StringComparison.Ordinal))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"])
                .Select(m => $"{m} {e.RoutePattern.RawText}"))
            .Order().ToArray();
        Assert.Equal(mapped, calls.Select(c => c.Key).Order().ToArray());

        foreach (var (key, http, request) in calls)
        {
            using var response = await http.SendAsync(request, Ct);
            var raw = await response.Content.ReadAsByteArrayAsync(Ct);

            Assert.True(
                response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NoContent,
                $"{key}: esperado 200 ou 204, veio {(int)response.StatusCode}");
            if (response.StatusCode == HttpStatusCode.NoContent)
            {
                Assert.True(raw.Length == 0, $"{key}: 204 com corpo");
                continue;
            }

            Assert.True(raw.Length > 0, $"{key}: 200 com corpo vazio");
            var root = JsonSerializer.Deserialize<JsonElement>(raw);
            Assert.True(root.ValueKind == JsonValueKind.Object, $"{key}: a raiz do 200 deve ser objeto, veio {root.ValueKind}");
        }
    }

    private static async Task<string> SeedStudentAsync(IServiceProvider sp)
    {
        var tag = Guid.NewGuid().ToString("N")[..10];
        var roles = sp.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        if (!await roles.RoleExistsAsync(RoleNames.Student))
        {
            await roles.CreateAsync(new IdentityRole<Guid>(RoleNames.Student));
        }

        var users = sp.GetRequiredService<UserManager<AppUser>>();
        var user = new AppUser { UserName = $"u{tag}", Email = $"u{tag}@exemplo.test" };
        Assert.True((await users.CreateAsync(user, Password)).Succeeded);
        await users.AddToRoleAsync(user, RoleNames.Student);

        var db = sp.GetRequiredService<AppDbContext>();
        var unit = new Unit($"Unidade {tag}");
        db.Units.Add(unit);
        var student = new Student(
            user.Id, unit.Id, $"M{tag}", "Aluno Sintético", $"rg{tag}", $"cpf{tag}", "Rua Fictícia, 1",
            Birth, "Responsável Sintético", "5A", new DateOnly(2026, 11, 10));
        student.ApproveByGuardian();
        db.Students.Add(student);
        var band = AgeBands.FromBirthDate(Birth, DateOnly.FromDateTime(DateTime.UtcNow));
        for (var i = 0; i < 2; i++)
        {
            var q = new Question(QuizType.Ambiental, band, $"Pergunta {tag} {i}", "Explicação.", [("A", false), ("B", true), ("C", false), ("D", false)]);
            q.Approve();
            db.Questions.Add(q);
        }

        await db.SaveChangesAsync(Ct);
        return user.UserName!;
    }
}
