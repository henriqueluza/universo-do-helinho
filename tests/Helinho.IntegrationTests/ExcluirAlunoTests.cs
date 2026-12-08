using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Helinho.Application.Abstractions;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Helinho.Web.Pages.Alunos;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Helinho.IntegrationTests;

/// <summary>Exclusão do aluno e de todos os dados dele (LGPD, #373). Um host para a classe (#215); cada teste cria alunos próprios. Dados sintéticos.</summary>
[Collection(PostgresCollection.Name)]
public class ExcluirAlunoTests(PostgresFixture postgres, ExcluirAlunoTests.SharedHost shared) : IClassFixture<ExcluirAlunoTests.SharedHost>
{
    private const string Password = "Senha-Sintetica-1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public sealed class SharedHost : IAsyncDisposable
    {
        private HelinhoWebFactory? _factory;

        internal LogCapturado Logs { get; } = new();
        internal Guid UnitId { get; private set; }
        internal Guid OtherUnitId { get; private set; }

        internal async Task<HelinhoWebFactory> GetAsync(PostgresFixture postgres)
        {
            if (_factory is not null)
            {
                return _factory;
            }

            var factory = new HelinhoWebFactory(postgres, configure: s => s.AddLogging(b => b.AddProvider(Logs)));
            await factory.EnsureDatabaseAsync();
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            UnitId = await db.Students.IgnoreQueryFilters().Where(s => s.Enrollment == "2026001").Select(s => s.UnitId).SingleAsync(Ct);
            OtherUnitId = await db.Units.Where(u => u.Id != UnitId).Select(u => u.Id).FirstAsync(Ct);
            return _factory = factory;
        }

        public async ValueTask DisposeAsync()
        {
            if (_factory is not null)
            {
                await _factory.DisposeAsync();
            }
        }
    }

    private sealed record Created(Guid StudentId, Guid UserId, string Enrollment, string Name);

    /// <summary>Aluno aprovado, com senha, e uma linha em cada tabela que guarda algo dele.</summary>
    private async Task<Created> CreateStudentAsync()
    {
        await using var scope = (await shared.GetAsync(postgres)).Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var tag = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var (enrollment, name, now) = ($"EXC-{tag}", $"Aluno Sintético {tag}", DateTimeOffset.UtcNow);
        var user = new AppUser { UserName = enrollment.ToLowerInvariant(), UnitId = shared.UnitId };
        var users = sp.GetRequiredService<UserManager<AppUser>>();
        Assert.True((await users.CreateAsync(user, Password)).Succeeded);
        await users.AddToRoleAsync(user, RoleNames.Student);
        await users.AddClaimAsync(user, new System.Security.Claims.Claim("sintetico", tag));
        await users.AddLoginAsync(user, new UserLoginInfo("sintetico", tag, "Sintético"));
        await users.SetAuthenticationTokenAsync(user, "sintetico", "token", tag);

        var db = sp.GetRequiredService<AppDbContext>();
        var student = new Student(user.Id, shared.UnitId, enrollment, name,
            "Rua Sintética, 3", new DateOnly(2017, 3, 1), "Responsável Fictício", "5A", new DateOnly(2026, 11, 22));
        student.ApproveByGuardian();
        var question = await db.Questions.AsNoTracking().FirstAsync(Ct);
        var session = new QuizSession(student.Id, question.QuizType, 1, now);
        db.AddRange(student, session, new QuizAnswer(session.Id, question.Id, "a", true, 10, now),
            new QuestProgress(student.Id, await db.DailyQuests.Select(q => q.Id).FirstAsync(Ct), new DateOnly(2026, 11, 30), 1),
            new StudentBadge(student.Id, await db.Badges.Select(b => b.Id).FirstAsync(Ct), now),
            new InventoryItem(student.Id, "chapeu-01", "Chapéu", "acessorio", "cabeca"),
            new PushToken(user.Id, $"push-{tag}", "android", now), new ApiSession(user.Id, $"hash-{tag}", now.AddHours(8)),
            new QueueJob(new JobRequest("email.student-access", student.Id, new JobPayload(), TimeSpan.FromHours(72)), now),
            new QueueJob(new JobRequest("email.password-reset", user.Id, new JobPayload(), TimeSpan.FromHours(1)), now));
        await db.SaveChangesAsync(Ct);
        // Aluno gravado pela versão anterior, com CPF e RG (sintéticos): a exclusão segue igual (ADR-0009, etapa expandir).
        await db.Database.ExecuteSqlAsync($"UPDATE \"Students\" SET \"Cpf\" = '000.000.000-00', \"Rg\" = 'FICT-RG-00' WHERE \"Id\" = {student.Id}", Ct);
        return new Created(student.Id, user.Id, enrollment, name);
    }

    /// <summary>Linhas do aluno, por tabela.</summary>
    private async Task<Dictionary<string, int>> RowsAsync(Created s)
    {
        await using var scope = (await shared.GetAsync(postgres)).Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var sessions = db.QuizSessions.Where(q => q.StudentId == s.StudentId).Select(q => q.Id);
        return new()
        {
            ["Students"] = await db.Students.IgnoreQueryFilters().CountAsync(x => x.Id == s.StudentId, Ct),
            ["AspNetUsers"] = await db.Users.CountAsync(x => x.Id == s.UserId, Ct),
            ["AspNetUserRoles"] = await db.UserRoles.CountAsync(x => x.UserId == s.UserId, Ct),
            ["AspNetUserClaims"] = await db.UserClaims.CountAsync(x => x.UserId == s.UserId, Ct),
            ["AspNetUserLogins"] = await db.UserLogins.CountAsync(x => x.UserId == s.UserId, Ct),
            ["AspNetUserTokens"] = await db.UserTokens.CountAsync(x => x.UserId == s.UserId, Ct),
            ["QuizSessions"] = await sessions.CountAsync(Ct),
            ["QuizAnswers"] = await db.QuizAnswers.CountAsync(a => sessions.Contains(a.SessionId), Ct),
            ["QuestProgress"] = await db.QuestProgress.CountAsync(x => x.StudentId == s.StudentId, Ct),
            ["StudentBadges"] = await db.StudentBadges.CountAsync(x => x.StudentId == s.StudentId, Ct),
            ["InventoryItems"] = await db.InventoryItems.CountAsync(x => x.StudentId == s.StudentId, Ct),
            ["PushTokens"] = await db.PushTokens.CountAsync(x => x.UserId == s.UserId, Ct),
            ["ApiSessions"] = await db.ApiSessions.CountAsync(x => x.UserId == s.UserId, Ct),
            ["QueueJobs"] = await db.QueueJobs.CountAsync(x => x.SubjectId == s.StudentId || x.SubjectId == s.UserId, Ct),
        };
    }

    private static void AllRows(Dictionary<string, int> rows, bool present) =>
        Assert.All(rows, r => Assert.True(present ? r.Value > 0 : r.Value == 0, $"{r.Key}: {r.Value} linha(s) do aluno"));

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, Guid studentId, string? enrollment, string? tokenPage = null)
    {
        var page = await client.GetStringAsync(tokenPage ?? $"/Alunos/Excluir/{studentId}", Ct);
        var token = Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        var fields = new Dictionary<string, string> { ["__RequestVerificationToken"] = token, ["Matricula"] = enrollment ?? "" };
        return await client.PostAsync($"/Alunos/Excluir/{studentId}", new FormUrlEncodedContent(fields), Ct);
    }

    [Fact]
    public async Task Admin_da_unidade_exclui_e_nada_do_aluno_sobra_em_nenhuma_tabela()
    {
        var (target, keeper) = (await CreateStudentAsync(), await CreateStudentAsync());
        using var admin = (await shared.GetAsync(postgres)).CreateFormClientAs(RoleNames.Admin, shared.UnitId);
        var adminId = admin.DefaultRequestHeaders.GetValues(TestAuthHandler.UserHeader).Single();
        AllRows(await RowsAsync(target), present: true);

        var edit = await admin.GetStringAsync($"/Alunos/Editar/{target.StudentId}", Ct);
        var response = await PostAsync(admin, target.StudentId, $" {target.Enrollment} ");

        Assert.Contains($"href=\"/Alunos/Excluir/{target.StudentId}\"", edit, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        AllRows(await RowsAsync(target), present: false);
        AllRows(await RowsAsync(keeper), present: true);
        var line = Assert.Single(shared.Logs.Linhas, l => l.Contains($"Aluno {target.StudentId} excluído", StringComparison.Ordinal));
        Assert.Contains($"pelo usuário {adminId} em ", line, StringComparison.Ordinal);
        Assert.DoesNotContain(target.Name, line, StringComparison.Ordinal);
        Assert.DoesNotContain(target.Enrollment, line, StringComparison.Ordinal);
        foreach (var url in new[] { "/", "/Desempenho", "/Alunos" }) // os agregados do painel seguem de pé sem o aluno
        {
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(url, Ct)).StatusCode);
        }
    }

    [Fact]
    public async Task Matricula_errada_ou_outra_unidade_nao_apaga()
    {
        var target = await CreateStudentAsync();
        var factory = await shared.GetAsync(postgres);
        using var admin = factory.CreateFormClientAs(RoleNames.Admin, shared.UnitId);
        using var other = factory.CreateFormClientAs(RoleNames.Admin, shared.OtherUnitId);

        foreach (var typed in new[] { null, target.Enrollment.ToLowerInvariant() })
        {
            var response = await PostAsync(admin, target.StudentId, typed);
            var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("id=\"resumo-erros\"", html, StringComparison.Ordinal);
            Assert.Contains(ExcluirModel.MismatchMessage, html, StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/Alunos/Excluir/{target.StudentId}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(other, target.StudentId, target.Enrollment, tokenPage: "/Alunos/Novo")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/Alunos/Excluir/{Guid.NewGuid()}", Ct)).StatusCode);
        AllRows(await RowsAsync(target), present: true);
    }

    [Fact]
    public async Task Master_exclui_pela_lista_e_a_sessao_do_jogo_vira_token_expired_na_hora()
    {
        var target = await CreateStudentAsync();
        var factory = await shared.GetAsync(postgres);
        using var game = factory.CreateClient();
        var login = await game.PostAsJsonAsync("/api/login", new { username = target.Enrollment, password = Password }, Ct);
        game.DefaultRequestHeaders.Authorization = new("Bearer", (await login.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("token").GetString());
        Assert.Equal(HttpStatusCode.OK, (await game.GetAsync("/api/user/stats", Ct)).StatusCode);
        using var master = factory.CreateFormClientAs(RoleNames.Master);

        var list = await master.GetStringAsync($"/Alunos?unidade={shared.UnitId}", Ct);
        var response = await PostAsync(master, target.StudentId, target.Enrollment);
        var after = await game.GetAsync("/api/user/stats", Ct);

        Assert.Contains("/Alunos/Excluir/", list, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        AllRows(await RowsAsync(target), present: false);
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
        using var body = JsonDocument.Parse(await after.Content.ReadAsStringAsync(Ct));
        Assert.Equal("token_expired", body.RootElement.GetProperty("error").GetString());
    }
}
