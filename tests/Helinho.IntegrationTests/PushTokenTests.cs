using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Helinho.Application.Abstractions;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Helinho.UnitTests;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Helinho.IntegrationTests;

/// <summary>POST /api/devices/push-token (P9): 204, idempotente, token migra entre alunos, validação com 400.</summary>
[Collection(PostgresCollection.Name)]
public class PushTokenTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Post_grava_para_o_aluno_autenticado_e_responde_204_sem_corpo()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var web = factory.WithTestSessions();
        var (studentId, userId) = await SeedStudentAsync(web);
        using var client = web.CreateStudentClient(studentId);

        var response = await client.PostAsJsonAsync("/api/devices/push-token", new { token = "tok-a-" + userId, platform = "android" }, Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync(Ct));
        var saved = Assert.Single(await RowsAsync(web, userId));
        Assert.Equal(("tok-a-" + userId, "android"), (saved.Token, saved.Platform));
    }

    [Fact]
    public async Task Registrar_o_mesmo_token_de_novo_nao_duplica_e_renova_a_data_de_registro()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var web = factory.WithTestSessions();
        var (studentId, userId) = await SeedStudentAsync(web);
        using var client = web.CreateStudentClient(studentId);
        var body = new { token = "tok-b-" + userId, platform = "ios" };

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/devices/push-token", body, Ct)).StatusCode);
        var first = Assert.Single(await RowsAsync(web, userId));
        await using (var scope = web.Services.CreateAsyncScope())
        {
            var stale = DateTimeOffset.UtcNow.AddDays(-80); // ADR-0010 §8.4: perto dos 90 dias da limpeza
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().PushTokens.Where(t => t.Id == first.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(t => t.RegisteredAt, stale), Ct);
        }

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/devices/push-token", body, Ct)).StatusCode);

        var renewed = Assert.Single(await RowsAsync(web, userId));
        Assert.Equal((first.Id, first.Token), (renewed.Id, renewed.Token)); // mesma linha: o push.deliver pendente continua valendo
        Assert.True(renewed.RegisteredAt >= first.RegisteredAt, "RegisteredAt não foi renovado.");
    }

    [Fact]
    public async Task Token_que_era_de_outro_aluno_passa_para_o_atual()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var web = factory.WithTestSessions();
        var (anaId, anaUser) = await SeedStudentAsync(web);
        var (biaId, biaUser) = await SeedStudentAsync(web);
        var token = "tablet-" + Guid.NewGuid();
        using var ana = web.CreateStudentClient(anaId);
        using var bia = web.CreateStudentClient(biaId);

        await ana.PostAsJsonAsync("/api/devices/push-token", new { token, platform = "android" }, Ct);
        var response = await bia.PostAsJsonAsync("/api/devices/push-token", new { token, platform = "android" }, Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await RowsAsync(web, anaUser));
        Assert.Equal(token, Assert.Single(await RowsAsync(web, biaUser)).Token);
    }

    [Fact]
    public async Task Mesmo_token_com_outra_plataforma_regrava_a_linha()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var web = factory.WithTestSessions();
        var (studentId, userId) = await SeedStudentAsync(web);
        using var client = web.CreateStudentClient(studentId);
        var token = "tok-p-" + userId;

        await client.PostAsJsonAsync("/api/devices/push-token", new { token, platform = "android" }, Ct);
        var response = await client.PostAsJsonAsync("/api/devices/push-token", new { token, platform = "ios" }, Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("ios", Assert.Single(await RowsAsync(web, userId)).Platform);
    }

    [Fact]
    public async Task Registros_paralelos_do_mesmo_token_deixam_uma_unica_linha()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var web = factory.WithTestSessions();
        var (anaId, anaUser) = await SeedStudentAsync(web);
        var (biaId, biaUser) = await SeedStudentAsync(web);
        var token = "paralelo-" + Guid.NewGuid();
        using var ana = web.CreateStudentClient(anaId);
        using var bia = web.CreateStudentClient(biaId);
        var body = new { token, platform = "android" };

        for (var round = 0; round < 5; round++)
        {
            var calls = new[] { ana, bia, ana, bia, ana }.Select(c => c.PostAsJsonAsync("/api/devices/push-token", body, Ct));
            var responses = await Task.WhenAll(calls);
            Assert.All(responses, r => Assert.Equal(HttpStatusCode.NoContent, r.StatusCode));
        }

        await using var scope = web.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Single(await db.PushTokens.AsNoTracking().Where(t => t.Token == token).ToListAsync(Ct));
        Assert.Equal(1, (await RowsAsync(web, anaUser)).Count + (await RowsAsync(web, biaUser)).Count);
    }

    public static TheoryData<string> InvalidBodies => new()
    {
        """{"token":"abc","platform":"windows"}""",
        """{"token":"abc","platform":"Android"}""",
        """{"token":"abc"}""",
        """{"token":"","platform":"ios"}""",
        """{"token":"   ","platform":"ios"}""",
        """{"platform":"ios"}""",
        """{"token":" abc","platform":"ios"}""",
        """{"token":null,"platform":null}""",
        "{}",
    };

    [Theory]
    [MemberData(nameof(InvalidBodies))]
    public async Task Corpo_invalido_responde_400_e_nao_grava(string body)
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var web = factory.WithTestSessions();
        var (studentId, userId) = await SeedStudentAsync(web);
        using var client = web.CreateStudentClient(studentId);

        var response = await client.PostAsync("/api/devices/push-token", new StringContent(body, System.Text.Encoding.UTF8, "application/json"), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync(Ct);
        Assert.Empty(JsonUtilityContract.Verify(json));
        Assert.Equal("invalid_push_token", JsonSerializer.Deserialize<JsonElement>(json).GetProperty("error").GetString());
        Assert.Empty(await RowsAsync(web, userId));
    }

    [Fact]
    public async Task Token_acima_de_512_caracteres_responde_400_e_o_limite_e_aceito()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var web = factory.WithTestSessions();
        var (studentId, userId) = await SeedStudentAsync(web);
        using var client = web.CreateStudentClient(studentId);

        var tooLong = await client.PostAsJsonAsync("/api/devices/push-token", new { token = new string('x', 513), platform = "ios" }, Ct);
        var atLimit = await client.PostAsJsonAsync("/api/devices/push-token", new { token = new string('y', 512), platform = "ios" }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, atLimit.StatusCode);
        Assert.Single(await RowsAsync(web, userId));
    }

    [Fact]
    public async Task Registrar_nao_envia_push_e_nao_escreve_o_token_no_log()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var logs = new CapturingLoggerProvider();
        var sender = new RecordingPushSender();
        var web = factory.WithTestSessions().WithWebHostBuilder(b => b
            .ConfigureLogging(l => l.AddProvider(logs))
            .ConfigureServices(s => s.AddSingleton<IPushSender>(sender)));
        var (studentId, _) = await SeedStudentAsync(web);
        using var client = web.CreateStudentClient(studentId);
        var token = "segredo-" + Guid.NewGuid().ToString("N");

        var response = await client.PostAsJsonAsync("/api/devices/push-token", new { token, platform = "android" }, Ct);

        var invalid = new string('z', 513);
        var rejected = await client.PostAsJsonAsync("/api/devices/push-token", new { token = invalid, platform = "android" }, Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.DoesNotContain(logs.Lines, l => l.Contains(invalid, StringComparison.Ordinal));
        Assert.Equal(0, sender.Calls);
        Assert.DoesNotContain(logs.Lines, l => l.Contains(token, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sem_token_responde_401_e_aluno_inexistente_403()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        await factory.EnsureDatabaseAsync();
        using var anonymous = factory.CreateClient();
        using var unknown = factory.WithTestSessions().CreateStudentClient(Guid.NewGuid());
        var body = JsonContent.Create(new { token = "abc", platform = "ios" });

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/devices/push-token", body, Ct)).StatusCode);
        var forbidden = await unknown.PostAsync("/api/devices/push-token", JsonContent.Create(new { token = "abc", platform = "ios" }), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Empty(JsonUtilityContract.Verify(await forbidden.Content.ReadAsStringAsync(Ct)));
    }

    private static async Task<List<PushToken>> RowsAsync(WebApplicationFactory<Program> web, Guid userId)
    {
        await using var scope = web.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.PushTokens.AsNoTracking().Where(t => t.UserId == userId).ToListAsync(Ct);
    }

    private static async Task<(Guid StudentId, Guid UserId)> SeedStudentAsync(WebApplicationFactory<Program> web)
    {
        await using var scope = web.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync(Ct);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var unit = new Unit($"Unidade {suffix}");
        var user = new AppUser { UserName = $"aluno{suffix}", UnitId = unit.Id };
        db.Users.Add(user);
        db.Units.Add(unit);
        var student = new Student(
            user.Id, unit.Id, $"P-{suffix}", "Aluno Fictício", "Rua Sintética, 1",
            new DateOnly(2016, 1, 1), "Responsável Fictício", "5A", new DateOnly(2026, 11, 10));
        db.Students.Add(student);
        await db.SaveChangesAsync(Ct);
        return (student.Id, user.Id);
    }

    private sealed class RecordingPushSender : IPushSender
    {
        public int Calls { get; private set; }

        public Task<PushSendResult> SendAsync(PushMessage message, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult<PushSendResult>(new PushSendResult.Sent("gravado"));
        }
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly List<string> _lines = [];

        public IReadOnlyList<string> Lines
        {
            get
            {
                lock (_lines)
                {
                    return [.. _lines];
                }
            }
        }

        public ILogger CreateLogger(string categoryName) => new Capture(_lines);

        public void Dispose()
        {
        }

        private sealed class Capture(List<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (lines)
                {
                    lines.Add(formatter(state, exception) + exception);
                }
            }
        }
    }
}
