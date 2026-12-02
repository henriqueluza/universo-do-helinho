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

    private sealed class LogCollector : ILoggerProvider, ILogger
    {
        public List<string> Lines { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Lines)
            {
                Lines.Add(formatter(state, exception));
            }
        }

        public void Dispose() { }
    }

    public sealed class SharedHost : IAsyncDisposable
    {
        private readonly LogCollector _logs = new();
        private HelinhoWebFactory? _factory;

        internal Guid UnitId { get; private set; }
        internal Guid OtherUnitId { get; private set; }

        internal async Task<HelinhoWebFactory> GetAsync(PostgresFixture postgres)
        {
            if (_factory is not null)
            {
                return _factory;
            }

            var factory = new HelinhoWebFactory(postgres, configure: s => s.AddLogging(b => b.AddProvider(_logs)));
            await factory.EnsureDatabaseAsync();
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            UnitId = await db.Students.IgnoreQueryFilters().Where(s => s.Enrollment == "2026001").Select(s => s.UnitId).SingleAsync(Ct);
            OtherUnitId = await db.Units.Where(u => u.Id != UnitId).Select(u => u.Id).FirstAsync(Ct);
            return _factory = factory;
        }

        internal IReadOnlyList<string> LogLines()
        {
            lock (_logs.Lines)
            {
                return [.. _logs.Lines];
            }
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
        var factory = await shared.GetAsync(postgres);
        await using var scope = factory.Services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var tag = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var enrollment = $"EXC-{tag}";
        var user = new AppUser { UserName = enrollment.ToLowerInvariant(), UnitId = shared.UnitId };
        var users = sp.GetRequiredService<UserManager<AppUser>>();
        Assert.True((await users.CreateAsync(user, Password)).Succeeded);
        await users.AddToRoleAsync(user, RoleNames.Student);
        await users.AddClaimAsync(user, new System.Security.Claims.Claim("sintetico", tag));
        await users.AddLoginAsync(user, new UserLoginInfo("sintetico", tag, "Sintético"));
        await users.SetAuthenticationTokenAsync(user, "sintetico", "token", tag);

        var db = sp.GetRequiredService<AppDbContext>();
        var name = $"Aluno Sintético {tag}";
        var student = new Student(user.Id, shared.UnitId, enrollment, name, "33.333.333-3", "333.333.333-33",
            "Rua Sintética, 3", new DateOnly(2017, 3, 1), "Responsável Fictício", "5A", new DateOnly(2026, 11, 22));
        student.SetGuardianEmail($"exc{tag.ToLowerInvariant()}@example.org");
        student.ApproveByGuardian();
        db.Students.Add(student);
        var question = await db.Questions.AsNoTracking().FirstAsync(Ct);
        var session = new QuizSession(student.Id, question.QuizType, 1, DateTimeOffset.UtcNow);
        db.QuizSessions.Add(session);
        db.QuizAnswers.Add(new QuizAnswer(session.Id, question.Id, "a", true, 10, DateTimeOffset.UtcNow));
        db.QuestProgress.Add(new QuestProgress(student.Id, await db.DailyQuests.Select(q => q.Id).FirstAsync(Ct), new DateOnly(2026, 11, 30), 1));
        db.StudentBadges.Add(new StudentBadge(student.Id, await db.Badges.Select(b => b.Id).FirstAsync(Ct), DateTimeOffset.UtcNow));
        db.InventoryItems.Add(new InventoryItem(student.Id, "chapeu-01", "Chapéu", "acessorio", "cabeca"));
        db.PushTokens.Add(new PushToken(user.Id, $"push-{tag}", "android", DateTimeOffset.UtcNow));
        db.ApiSessions.Add(new ApiSession(user.Id, $"hash-{tag}", DateTimeOffset.UtcNow.AddHours(8)));
        db.QueueJobs.Add(new QueueJob(new JobRequest("email.student-access", student.Id, new JobPayload(), TimeSpan.FromHours(72)), DateTimeOffset.UtcNow));
        db.QueueJobs.Add(new QueueJob(new JobRequest("email.password-reset", user.Id, new JobPayload(), TimeSpan.FromHours(1)), DateTimeOffset.UtcNow));
        await db.SaveChangesAsync(Ct);
        return new Created(student.Id, user.Id, enrollment, name);
    }

    /// <summary>Linhas que sobram do aluno, por tabela.</summary>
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
        var target = await CreateStudentAsync();
        var keeper = await CreateStudentAsync();
        var factory = await shared.GetAsync(postgres);
        using var admin = factory.CreateFormClientAs(RoleNames.Admin, shared.UnitId);
        var adminId = admin.DefaultRequestHeaders.GetValues(TestAuthHandler.UserHeader).Single();
        Assert.All(await RowsAsync(target), r => Assert.True(r.Value > 0, $"{r.Key} sem linha antes da exclusão"));

        var edit = await admin.GetStringAsync($"/Alunos/Editar/{target.StudentId}", Ct);
        var response = await PostAsync(admin, target.StudentId, $" {target.Enrollment} ");

        Assert.Contains($"href=\"/Alunos/Excluir/{target.StudentId}\"", edit, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.All(await RowsAsync(target), r => Assert.True(r.Value == 0, $"{r.Key} ainda tem {r.Value} linha(s) do aluno"));
        Assert.All(await RowsAsync(keeper), r => Assert.True(r.Value > 0, $"{r.Key} perdeu linha de outro aluno"));

        var line = Assert.Single(shared.LogLines(), l => l.Contains(target.StudentId.ToString(), StringComparison.Ordinal) && l.Contains("excluído", StringComparison.Ordinal));
        Assert.Contains($"pelo usuário {adminId} em ", line, StringComparison.Ordinal);
        Assert.DoesNotContain(target.Name, line, StringComparison.Ordinal);
        Assert.DoesNotContain(target.Enrollment, line, StringComparison.Ordinal);

        // Os agregados do painel seguem de pé sem o aluno.
        foreach (var url in new[] { "/", "/Desempenho", "/Alunos" })
        {
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(url, Ct)).StatusCode);
        }
    }

    [Fact]
    public async Task Matricula_errada_nao_apaga_e_mostra_o_erro()
    {
        var target = await CreateStudentAsync();
        using var admin = (await shared.GetAsync(postgres)).CreateFormClientAs(RoleNames.Admin, shared.UnitId);

        var empty = await PostAsync(admin, target.StudentId, null);
        var wrong = await PostAsync(admin, target.StudentId, target.Enrollment.ToLowerInvariant());

        foreach (var response in new[] { empty, wrong })
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));
            Assert.Contains("id=\"resumo-erros\"", html, StringComparison.Ordinal);
            Assert.Contains(ExcluirModel.MismatchMessage, html, StringComparison.Ordinal);
        }

        Assert.All(await RowsAsync(target), r => Assert.True(r.Value > 0, $"{r.Key} perdeu linha com matrícula errada"));
    }

    [Fact]
    public async Task Admin_de_outra_unidade_recebe_404_e_o_aluno_fica()
    {
        var target = await CreateStudentAsync();
        var factory = await shared.GetAsync(postgres);
        using var other = factory.CreateFormClientAs(RoleNames.Admin, shared.OtherUnitId);

        var get = await other.GetAsync($"/Alunos/Excluir/{target.StudentId}", Ct);
        var post = await PostAsync(other, target.StudentId, target.Enrollment, tokenPage: "/Alunos/Novo");

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/Alunos/Excluir/{Guid.NewGuid()}", Ct)).StatusCode);
        Assert.All(await RowsAsync(target), r => Assert.True(r.Value > 0, $"{r.Key} perdeu linha por pedido de outra unidade"));
    }

    [Fact]
    public async Task Master_exclui_a_partir_da_lista()
    {
        var target = await CreateStudentAsync();
        using var master = (await shared.GetAsync(postgres)).CreateFormClientAs(RoleNames.Master);

        var list = await master.GetStringAsync($"/Alunos?unidade={shared.UnitId}", Ct);
        var response = await PostAsync(master, target.StudentId, target.Enrollment);

        Assert.Contains("/Alunos/Excluir/", list, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(0, (await RowsAsync(target)).Values.Sum());
    }

    [Fact]
    public async Task Sessao_do_jogo_do_aluno_excluido_responde_token_expired_na_hora()
    {
        var target = await CreateStudentAsync();
        var factory = await shared.GetAsync(postgres);
        using var game = factory.CreateClient();
        var login = await game.PostAsJsonAsync("/api/login", new { username = target.Enrollment, password = Password }, Ct);
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("token").GetString();
        game.DefaultRequestHeaders.Authorization = new("Bearer", token);
        Assert.Equal(HttpStatusCode.OK, (await game.GetAsync("/api/user/stats", Ct)).StatusCode);
        using var admin = factory.CreateFormClientAs(RoleNames.Admin, shared.UnitId);

        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(admin, target.StudentId, target.Enrollment)).StatusCode);
        var after = await game.GetAsync("/api/user/stats", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
        using var body = JsonDocument.Parse(await after.Content.ReadAsStringAsync(Ct));
        Assert.Equal("token_expired", body.RootElement.GetProperty("error").GetString());
    }
}
