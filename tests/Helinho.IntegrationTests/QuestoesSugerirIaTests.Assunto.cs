using System.Net;
using System.Text.Json;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Helinho.IntegrationTests;

/// <summary>Issue #341: campo Assunto e resposta JSON do "Sugerir" (ADR-0004 §15, ADR-0007).</summary>
public partial class QuestoesSugerirIaTests
{
    private static async Task<(HttpStatusCode Status, string Body)> PostJsonAsync(HttpClient client, Dictionary<string, string> fields)
    {
        var page = await client.GetStringAsync(Url, Ct);
        fields["__RequestVerificationToken"] = TokenPattern().Match(page).Groups[1].Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, Sugerir) { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Accept.ParseAdd("application/json");
        var response = await client.SendAsync(request, Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<AiGenerationJob> LastJobAsync(HelinhoWebFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().AiGenerationJobs.AsNoTracking()
            .OrderByDescending(j => j.CreatedAt).FirstAsync(Ct);
    }

    [Fact]
    public async Task O_bloco_tem_o_campo_Assunto_opcional()
    {
        var factory = await StartAsync();
        using var client = factory.CreateClientAs(RoleNames.Admin);

        var page = WebUtility.HtmlDecode(await client.GetStringAsync(Url, Ct));

        Assert.Contains("Assunto (opcional)", page, StringComparison.Ordinal);
        Assert.Contains("name=\"Subject\"", page, StringComparison.Ordinal);
        Assert.Contains("src=\"/js/sugerir-ia.js", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Com_a_IA_desligada_o_script_do_Sugerir_nao_e_carregado_e_o_script_nao_usa_innerHTML()
    {
        var factory = await StartAsync(enabled: false);
        using var client = factory.CreateClientAs(RoleNames.Admin);

        var page = await client.GetStringAsync(Url, Ct);
        var script = await client.GetStringAsync("/js/sugerir-ia.js", Ct);

        Assert.DoesNotContain("sugerir-ia.js", page, StringComparison.Ordinal);
        Assert.DoesNotContain("innerHTML", script, StringComparison.Ordinal);
        Assert.DoesNotContain("eval(", script, StringComparison.Ordinal);
    }

    [Fact]
    public async Task O_script_garante_foco_no_resultado_e_no_Confirm_deixa_o_foco_no_botao()
    {
        var factory = await StartAsync();
        using var client = factory.CreateClientAs(RoleNames.Admin);

        var script = await client.GetStringAsync("/js/sugerir-ia.js", Ct);

        Assert.Contains("resultado.tabIndex = -1; resultado.focus()", script, StringComparison.Ordinal);
        Assert.Contains("if (d.state === 'Confirm') resultado.querySelector('button')?.focus();", script, StringComparison.Ordinal);
        Assert.DoesNotContain("status.textContent = resultado.textContent", script, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sugerir_com_assunto_grava_o_assunto_saneado_no_pedido_e_o_campo_volta_preenchido()
    {
        var factory = await StartAsync(draft: Draft("Qual é a pergunta sugerida sobre reciclagem no teste?"));
        using var client = factory.CreateClientAs(RoleNames.Admin);
        var form = Form();
        form["Subject"] = "  reciclagem   <b>de</b> lixo ";

        var (status, _, html) = await PostAsync(client, Sugerir, form);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("reciclagem bde/b lixo", (await LastJobAsync(factory)).Subject);
        Assert.Contains("name=\"Subject\" value=\"  reciclagem   <b>de</b> lixo \"", html, StringComparison.Ordinal); // decodificado: no HTML cru vai codificado
    }

    [Theory]
    [InlineData("contato@example.com")]
    [InlineData("123456")]
    [InlineData("tema muito longo")]
    public async Task Assunto_recusado_falha_sem_chamar_a_IA_sem_gastar_cota_e_sem_ecoar_o_texto(string subject)
    {
        if (subject == "tema muito longo") subject = new string('a', AiGenerationJob.SubjectMax + 1);
        var factory = await StartAsync(draft: Draft("Qual é a pergunta que não deve ser pedida com assunto ruim?"));
        using var client = factory.CreateClientAs(RoleNames.Admin);
        var form = Form();
        form["Subject"] = subject;
        var jobsBefore = await CountJobsAsync(factory);

        var (status, raw, html) = await PostAsync(client, Sugerir, form);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(0, shared.Generator.Calls);
        Assert.DoesNotContain("ai-flag", html, StringComparison.Ordinal);
        Assert.Contains("O que você escreveu continua aqui.", html, StringComparison.Ordinal); // estado Failed com a mensagem
        Assert.Equal(1, Occurrences(html, subject)); // só no value do campo; a mensagem não o repete
        Assert.Equal(jobsBefore, await CountJobsAsync(factory)); // recusa não gasta cota
        _ = raw;
    }

    private static async Task<int> CountJobsAsync(HelinhoWebFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().AiGenerationJobs.AsNoTracking().CountAsync(Ct);
    }

    private static int Occurrences(string text, string part)
    {
        var count = 0;
        for (var i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + part.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    [Fact]
    public async Task Com_Accept_JSON_o_Sugerir_responde_JSON_sem_cache_com_os_campos_e_nao_salva()
    {
        var factory = await StartAsync(draft: Draft("Qual é a pergunta sugerida para o teste em JSON?"));
        using var client = factory.CreateClientAs(RoleNames.Admin);
        var before = await CountQuestionsAsync(factory);

        var (status, body) = await PostJsonAsync(client, Form());

        Assert.Equal(HttpStatusCode.OK, status);
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        Assert.Equal("Filled", root.GetProperty("state").GetString());
        Assert.True(Guid.TryParse(root.GetProperty("aiJobId").GetString(), out _));
        var draft = root.GetProperty("draft");
        Assert.Equal("Qual é a pergunta sugerida para o teste em JSON?", draft.GetProperty("statement").GetString());
        Assert.Equal(4, draft.GetProperty("options").GetArrayLength());
        Assert.Equal(2, draft.GetProperty("correct").GetInt32());
        Assert.Equal(before, await CountQuestionsAsync(factory));
    }

    [Fact]
    public async Task Com_Accept_JSON_falha_e_confirmacao_vem_como_estado_sem_campos()
    {
        var factory = await StartAsync(draft: null);
        using var client = factory.CreateClientAs(RoleNames.Admin);

        var failed = JsonDocument.Parse((await PostJsonAsync(client, Form())).Body).RootElement;
        var text = Form(statement: "Já escrevi algo aqui");
        var confirm = JsonDocument.Parse((await PostJsonAsync(client, text)).Body).RootElement;

        Assert.Equal("Failed", failed.GetProperty("state").GetString());
        Assert.False(string.IsNullOrWhiteSpace(failed.GetProperty("message").GetString()));
        Assert.Equal(JsonValueKind.Null, failed.GetProperty("draft").ValueKind);
        Assert.Equal("Confirm", confirm.GetProperty("state").GetString());
        Assert.Equal(1, shared.Generator.Calls);
    }
}
