using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Helinho.Application.Ai;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Helinho.IntegrationTests;

/// <summary>Issue #438: "Aprovar todas" as sugestões pendentes de um pedido (ADR-0009 §2). Um host por classe.</summary>
[Collection(PostgresCollection.Name)]
public partial class AiAprovarTodasTests(PostgresFixture postgres)
{
    private static readonly string[] Four = ["Um", "Dois", "Três", "Quatro"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex Token();

    private async Task<HelinhoWebFactory> NewFactoryAsync()
    {
        var factory = new HelinhoWebFactory(postgres, configure: services => services.Configure<AiOptions>(o => o.Provider = AiOptions.Fake));
        await factory.EnsureDatabaseAsync();
        return factory;
    }

    private static async Task<(Guid Job, List<Guid> Ids)> SeedAsync(HelinhoWebFactory factory, params string[] statements)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var job = new AiGenerationJob(AiJobKind.Batch, QuizType.Esportivo, AgeBand.Age8To10, statements.Length, null, Guid.NewGuid(), DateTimeOffset.UtcNow.AddSeconds(-30));
        job.Succeed(new AiJobUsage("Fake", "fake-v1", "gerar-questoes.v1", 10, 20, TimeSpan.FromSeconds(1)), new AiJobCounts(statements.Length, statements.Length, 0, 0), DateTimeOffset.UtcNow);
        db.AiGenerationJobs.Add(job);
        var items = statements.Select((s, i) => new AiQuestionSuggestion(job.Id, i, s, Four, 1, "Explicação sintética.")).ToList();
        db.AiQuestionSuggestions.AddRange(items);
        await db.SaveChangesAsync(Ct);
        return (job.Id, [.. items.Select(s => s.Id)]);
    }

    private static async Task<FormUrlEncodedContent> FormAsync(HttpClient client, Guid job, params (string Key, string Value)[] fields)
    {
        var token = Token().Match(await client.GetStringAsync($"/Questoes/Ia/{job}", Ct)).Groups[1].Value;
        return new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value)).Append(new("__RequestVerificationToken", token)));
    }

    private static async Task<HttpResponseMessage> AprovarTodasAsync(HttpClient client, Guid job, int expected) =>
        await client.PostAsync($"/Questoes/Ia/{job}?handler=AprovarTodas",
            await FormAsync(client, job, ("expected", expected.ToString(CultureInfo.InvariantCulture))), Ct);

    private static async Task<(List<Question> Questions, List<AiQuestionSuggestion> Suggestions)> ReadAsync(HelinhoWebFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return (await db.Questions.AsNoTracking().Where(q => q.Origin == QuestionOrigin.Ai).ToListAsync(Ct),
            await db.AiQuestionSuggestions.AsNoTracking().OrderBy(s => s.Position).ToListAsync(Ct));
    }

    private static async Task<string> FollowAsync(HttpClient client, HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await client.GetStringAsync(response.Headers.Location!, Ct));

    [Fact]
    public async Task Acao_aparece_com_duas_ou_mais_pendentes_e_confirma_a_quantidade()
    {
        await using var factory = await NewFactoryAsync();
        using var client = factory.CreateClientAs(RoleNames.Admin);
        var (many, _) = await SeedAsync(factory, "Primeira sugestão sintética?", "Segunda sugestão sintética?", "Terceira sugestão sintética?");
        var (one, _) = await SeedAsync(factory, "Única sugestão sintética?");

        var html = await client.GetStringAsync($"/Questoes/Ia/{many}", Ct);
        var single = await client.GetStringAsync($"/Questoes/Ia/{one}", Ct);

        Assert.Contains("id=\"ia-aprovar-todas\"", html, StringComparison.Ordinal);
        Assert.Contains("Aprovar 3 questões de uma vez?", html, StringComparison.Ordinal);
        Assert.Contains("name=\"expected\" value=\"3\"", html, StringComparison.Ordinal);
        Assert.Contains("handler=AprovarTodas", html, StringComparison.Ordinal);
        Assert.DoesNotContain("ia-aprovar-todas", single, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lote_todo_valido_cria_as_questoes_aprovadas_com_origem_IA_quem_e_quando()
    {
        await using var factory = await NewFactoryAsync();
        using var client = factory.CreateFormClientAs(RoleNames.Master);
        var (job, _) = await SeedAsync(factory, "Primeira sugestão sintética?", "Segunda sugestão sintética?", "Terceira sugestão sintética?");

        using var response = await AprovarTodasAsync(client, job, 3);
        var html = await FollowAsync(client, response);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("3 sugestões aprovadas.", html, StringComparison.Ordinal);
        Assert.DoesNotContain("ia-aprovar-todas", html, StringComparison.Ordinal);
        var (questions, suggestions) = await ReadAsync(factory);
        Assert.Equal(3, questions.Count);
        Assert.All(questions, q => Assert.Equal((QuestionStatus.Approved, QuestionOrigin.Ai, job), (q.Status, q.Origin, q.AiJobId)));
        Assert.All(suggestions, s => Assert.Equal(AiSuggestionStatus.Approved, s.Status));
        Assert.All(suggestions, s => Assert.NotNull(s.QuestionId));
    }

    [Fact]
    public async Task Repetida_do_banco_e_repetida_do_lote_continuam_pendentes_e_a_tela_diz_o_motivo()
    {
        await using var factory = await NewFactoryAsync();
        using var client = factory.CreateFormClientAs(RoleNames.Admin);
        var (job, _) = await SeedAsync(factory, "Sugestão que já existe?", "Boa sugestão sintética?", "Boa sugestão sintética!");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var existing = new Question(QuizType.Esportivo, AgeBand.Age8To10, "Sugestão que já existe?", "Explicação.", [("A", true), ("B", false), ("C", false), ("D", false)]);
            existing.Approve();
            db.Questions.Add(existing);
            await db.SaveChangesAsync(Ct);
        }

        using var response = await AprovarTodasAsync(client, job, 3);
        var html = await FollowAsync(client, response);

        Assert.Contains("1 sugestão aprovada; 2 ficaram pendentes: 1 repete uma questão que já existe e 1 repete outra sugestão deste pedido aprovada agora.", html, StringComparison.Ordinal);
        var (questions, suggestions) = await ReadAsync(factory);
        Assert.Equal("Boa sugestão sintética?", Assert.Single(questions).Statement);
        Assert.Equal([AiSuggestionStatus.Pending, AiSuggestionStatus.Approved, AiSuggestionStatus.Pending], suggestions.Select(s => s.Status));
        Assert.Contains("ia-aprovar-todas", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Envio_repetido_nao_cria_questao_duplicada()
    {
        await using var factory = await NewFactoryAsync();
        using var client = factory.CreateFormClientAs(RoleNames.Admin);
        var (job, _) = await SeedAsync(factory, "Primeira sugestão sintética?", "Segunda sugestão sintética?");

        using var first = await AprovarTodasAsync(client, job, 2);
        using var again = await AprovarTodasAsync(client, job, 2);
        var html = await FollowAsync(client, again);

        Assert.Equal(HttpStatusCode.Redirect, again.StatusCode);
        Assert.Contains("nenhuma sugestão foi aprovada", html, StringComparison.Ordinal);
        Assert.Equal(2, (await ReadAsync(factory)).Questions.Count);
    }

    [Fact]
    public async Task Quantidade_confirmada_diferente_da_pendente_nao_aprova_nada()
    {
        await using var factory = await NewFactoryAsync();
        using var client = factory.CreateFormClientAs(RoleNames.Admin);
        var (job, _) = await SeedAsync(factory, "Primeira sugestão sintética?", "Segunda sugestão sintética?");

        using var response = await AprovarTodasAsync(client, job, 5);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Empty((await ReadAsync(factory)).Questions);
    }

    [Fact]
    public async Task Sugestao_que_o_dominio_recusa_continua_pendente_e_a_tela_diz_que_o_conteudo_e_invalido()
    {
        await using var factory = await NewFactoryAsync();
        using var client = factory.CreateFormClientAs(RoleNames.Admin);
        var (job, ids) = await SeedAsync(factory, "Primeira sugestão sintética?", "Segunda sugestão sintética?");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            // O construtor da sugestão recusa índice fora de 0..3; direto no banco, a linha existe e nenhuma alternativa fica certa.
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var broken = await db.AiQuestionSuggestions.SingleAsync(x => x.Id == ids[1], Ct);
            db.Entry(broken).Property(x => x.CorrectIndex).CurrentValue = 9;
            await db.SaveChangesAsync(Ct);
        }

        using var response = await AprovarTodasAsync(client, job, 2);
        var html = await FollowAsync(client, response);

        Assert.Contains("1 sugestão aprovada; 1 ficou pendente: 1 tem conteúdo inválido.", html, StringComparison.Ordinal);
        var (questions, suggestions) = await ReadAsync(factory);
        Assert.Equal("Primeira sugestão sintética?", Assert.Single(questions).Statement);
        Assert.Equal([AiSuggestionStatus.Approved, AiSuggestionStatus.Pending], suggestions.Select(x => x.Status));
    }

    [Fact]
    public async Task So_entram_as_pendentes_do_pedido_e_quem_nao_pode_revisar_nao_aprova()
    {
        await using var factory = await NewFactoryAsync();
        using var admin = factory.CreateFormClientAs(RoleNames.Admin);
        using var student = factory.CreateFormClientAs(RoleNames.Student);
        using var anonymous = factory.CreateAnonymousClient();
        var (job, ids) = await SeedAsync(factory, "Primeira sugestão sintética?", "Segunda sugestão sintética?", "Terceira sugestão sintética?");
        var (other, _) = await SeedAsync(factory, "Outra sugestão sintética A?", "Outra sugestão sintética B?");
        using var discard = await admin.PostAsync($"/Questoes/Ia/{job}?handler=Descartar&id={ids[2]}", await FormAsync(admin, job), Ct);

        // A autorização roda antes da checagem do token: 403 e redirect de login provam a recusa por papel, não por 400.
        using var denied = await student.PostAsync($"/Questoes/Ia/{job}?handler=AprovarTodas", new FormUrlEncodedContent([new("expected", "2")]), Ct);
        using var login = await anonymous.PostAsync($"/Questoes/Ia/{job}?handler=AprovarTodas", new FormUrlEncodedContent([new("expected", "2")]), Ct);
        Assert.Empty((await ReadAsync(factory)).Questions);

        using var approved = await AprovarTodasAsync(admin, job, 2);
        using var missing = await admin.PostAsync($"/Questoes/Ia/{Guid.NewGuid()}?handler=AprovarTodas", await FormAsync(admin, job, ("expected", "2")), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.Contains("/Entrar", login.Headers.Location!.OriginalString, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, approved.StatusCode);
        var (questions, suggestions) = await ReadAsync(factory);
        Assert.Equal(2, questions.Count);
        Assert.Equal(
            [AiSuggestionStatus.Approved, AiSuggestionStatus.Approved, AiSuggestionStatus.Discarded],
            suggestions.Where(s => s.JobId == job).Select(s => s.Status));
        Assert.All(suggestions.Where(s => s.JobId == other), s => Assert.Equal(AiSuggestionStatus.Pending, s.Status));
    }
}

/// <summary>Issue #438: com a IA desligada, "Aprovar todas" responde 404 e nada é aprovado. Um host por classe.</summary>
[Collection(PostgresCollection.Name)]
public partial class AiAprovarTodasDesligadaTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex Token();

    [Fact]
    public async Task Com_a_IA_desligada_responde_404_e_nao_aprova_nada()
    {
        await using var factory = new HelinhoWebFactory(postgres, configure: services => services.Configure<AiOptions>(o => o.Provider = AiOptions.Off));
        await factory.EnsureDatabaseAsync();
        using var admin = factory.CreateFormClientAs(RoleNames.Admin);
        Guid job;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var seeded = new AiGenerationJob(AiJobKind.Batch, QuizType.Esportivo, AgeBand.Age8To10, 2, null, Guid.NewGuid(), DateTimeOffset.UtcNow.AddSeconds(-30));
            seeded.Succeed(new AiJobUsage("Fake", "fake-v1", "gerar-questoes.v1", 10, 20, TimeSpan.FromSeconds(1)), new AiJobCounts(2, 2, 0, 0), DateTimeOffset.UtcNow);
            db.AiGenerationJobs.Add(seeded);
            db.AiQuestionSuggestions.AddRange(
                new AiQuestionSuggestion(seeded.Id, 0, "Primeira sugestão sintética?", ["Um", "Dois", "Três", "Quatro"], 1, "Explicação sintética."),
                new AiQuestionSuggestion(seeded.Id, 1, "Segunda sugestão sintética?", ["Um", "Dois", "Três", "Quatro"], 1, "Explicação sintética."));
            await db.SaveChangesAsync(Ct);
            job = seeded.Id;
        }

        // O token vem de outra tela do painel (a do pedido também é 404 com a IA desligada).
        var token = Token().Match(await admin.GetStringAsync("/Questoes", Ct)).Groups[1].Value;
        using var response = await admin.PostAsync($"/Questoes/Ia/{job}?handler=AprovarTodas",
            new FormUrlEncodedContent([new("expected", "2"), new("__RequestVerificationToken", token)]), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await using var check = factory.Services.CreateAsyncScope();
        var checkDb = check.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Empty(await checkDb.Questions.AsNoTracking().Where(q => q.Origin == QuestionOrigin.Ai).ToListAsync(Ct));
        Assert.All(await checkDb.AiQuestionSuggestions.AsNoTracking().ToListAsync(Ct), x => Assert.Equal(AiSuggestionStatus.Pending, x.Status));
    }
}
