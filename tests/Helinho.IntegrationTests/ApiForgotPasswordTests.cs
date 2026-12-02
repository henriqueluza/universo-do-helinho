using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Helinho.Application.Abstractions;
using Helinho.Application.Email;
using Helinho.Application.Identidade;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Helinho.Infrastructure.Seeding;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Helinho.IntegrationTests;

/// <summary>POST /forgot-password (P23, #368): sempre 204, e o pedido de acesso só entra na fila para aluno apto. Um host por classe.</summary>
[Collection(PostgresCollection.Name)]
public class ApiForgotPasswordTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly MutableClock _clock = new();
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class MutableClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
    }

    private sealed record Account(string Enrollment, string UserName, string Email, Guid UserId, Guid StudentId);

    public async ValueTask InitializeAsync()
    {
        _factory = new HelinhoWebFactory(postgres).WithWebHostBuilder(b =>
        {
            b.UseSetting("Api:Auth:LoginRateLimit", "1000");
            b.ConfigureServices(s => s.Replace(ServiceDescriptor.Singleton<IClock>(_clock)));
        });
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<DatabaseSeeder>().RunAsync(Ct);
        }

        _client = _factory.CreateClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    private async Task<Account> CreateAsync(string role, bool approved = true, string? guardianEmail = "resp.sintetico@example.org", bool password = true)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var users = sp.GetRequiredService<UserManager<AppUser>>();
        var tag = Guid.NewGuid().ToString("N")[..10];
        var user = new AppUser { UserName = $"u{tag}", Email = $"u{tag}@exemplo.test" };
        Assert.True((password ? await users.CreateAsync(user, "Senha-Sintetica-1") : await users.CreateAsync(user)).Succeeded);
        await users.AddToRoleAsync(user, role);
        if (role != RoleNames.Student)
        {
            return new Account("", user.UserName, user.Email, user.Id, Guid.Empty);
        }

        var db = sp.GetRequiredService<AppDbContext>();
        var unit = new Unit($"Unidade {tag}");
        db.Units.Add(unit);
        var student = new Student(
            user.Id, unit.Id, $"M{tag}", "Aluno Sintético", $"rg{tag}", $"cpf{tag}", "Rua Fictícia, 1",
            new DateOnly(2016, 5, 5), "Responsável Sintético", "5A", new DateOnly(2026, 11, 10));
        if (guardianEmail is not null)
        {
            student.SetGuardianEmail(guardianEmail);
        }

        student.SetGuardianApproval(approved, Guid.NewGuid(), DateTimeOffset.UtcNow);
        db.Students.Add(student);
        await db.SaveChangesAsync(Ct);
        return new Account($"M{tag}", user.UserName, user.Email, user.Id, student.Id);
    }

    private async Task<int> AccessJobsAsync(Guid subjectId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().QueueJobs
            .CountAsync(j => j.Type == EmailJobTypes.StudentAccess && j.SubjectId == subjectId, Ct);
    }

    private static async Task AssertNoContentAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(Ct));
    }

    private Task<HttpResponseMessage> ForgotAsync(string username) =>
        _client.PostAsJsonAsync("/api/forgot-password", new { username }, Ct);

    [Theory]
    [InlineData("enrollment", true)]
    [InlineData("username", true)]
    [InlineData("email", true)]
    [InlineData("enrollment", false)] // sem senha: o tratador manda o primeiro acesso
    public async Task Aluno_apto_responde_204_e_enfileira_o_acesso_do_painel(string kind, bool password)
    {
        var account = await CreateAsync(RoleNames.Student, password: password);
        var username = kind switch { "enrollment" => account.Enrollment, "username" => account.UserName, _ => account.Email };

        await AssertNoContentAsync(await ForgotAsync($"  {username} "));

        Assert.Equal(1, await AccessJobsAsync(account.StudentId));
    }

    [Fact]
    public async Task Sem_enumeracao_todo_caso_inapto_ou_corpo_invalido_responde_o_mesmo_204()
    {
        var pending = await CreateAsync(RoleNames.Student, approved: false);
        var withoutEmail = await CreateAsync(RoleNames.Student, guardianEmail: null);
        var admin = await CreateAsync(RoleNames.Admin);

        foreach (var username in new[] { "nao-existe-ninguem", pending.Enrollment, withoutEmail.Enrollment, admin.UserName, admin.Email, "", new string('a', 1000) })
        {
            await AssertNoContentAsync(await ForgotAsync(username));
        }

        await AssertNoContentAsync(await _client.PostAsJsonAsync("/api/forgot-password", new { }, Ct));
        await AssertNoContentAsync(await _client.PostAsync("/api/forgot-password", new StringContent("{", Encoding.UTF8, "application/json"), Ct));
        await AssertNoContentAsync(await _client.PostAsync("/api/forgot-password", new StringContent("x", Encoding.UTF8, "text/plain"), Ct));
        foreach (var subject in new[] { pending.StudentId, withoutEmail.StudentId, admin.UserId })
        {
            Assert.Equal(0, await AccessJobsAsync(subject));
        }
    }

    [Fact]
    public async Task Com_envio_pendente_novo_pedido_nao_duplica_nem_em_outra_janela()
    {
        var account = await CreateAsync(RoleNames.Student);

        await AssertNoContentAsync(await ForgotAsync(account.Enrollment));
        _clock.UtcNow = _clock.UtcNow.AddMinutes(10); // fora da janela de idempotência de 120 s
        await AssertNoContentAsync(await ForgotAsync(account.UserName));

        Assert.Equal(1, await AccessJobsAsync(account.StudentId));
    }

    [Fact]
    public async Task Os_dois_caminhos_passam_pelo_mesmo_piso_de_tempo()
    {
        var account = await CreateAsync(RoleNames.Student);
        // Folga para a resolução do relógio do sistema; o piso garante o mínimo nos dois caminhos.
        var floor = ForgotPasswordHandler.Floor - TimeSpan.FromMilliseconds(20);

        foreach (var username in new[] { account.Enrollment, "nao-existe-ninguem" })
        {
            var watch = Stopwatch.StartNew();
            await AssertNoContentAsync(await ForgotAsync(username));
            Assert.True(watch.Elapsed >= floor, $"{username}: {watch.Elapsed}");
        }

        Assert.Equal(1, await AccessJobsAsync(account.StudentId));
    }
}
