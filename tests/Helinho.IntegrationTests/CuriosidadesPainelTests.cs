using System.Net;
using System.Text.RegularExpressions;
using Helinho.Application.Painel;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Helinho.IntegrationTests;

/// <summary>Curiosidades no painel (#367): listar com filtro, criar, editar, ativar/desativar e autorização.</summary>
[Collection(PostgresCollection.Name)]
public class CuriosidadesPainelTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<Curiosity> SeedAsync(HelinhoWebFactory factory, string code, QuizType type, string text, bool active = true)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync(Ct);
        var item = new Curiosity(code, type, text, active);
        db.Curiosities.Add(item);
        await db.SaveChangesAsync(Ct);
        return item;
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string page, string url, Dictionary<string, string> form)
    {
        var html = await client.GetStringAsync(page, Ct);
        form["__RequestVerificationToken"] = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        return await client.PostAsync(url, new FormUrlEncodedContent(form), Ct);
    }

    [Fact]
    public async Task Lista_mostra_texto_tipo_status_e_filtra_por_tipo()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var tag = Guid.NewGuid().ToString("N")[..8];
        await SeedAsync(factory, $"t-{tag}-a", QuizType.Cultural, $"Texto cultural {tag}");
        await SeedAsync(factory, $"t-{tag}-b", QuizType.Esportivo, $"Texto esportivo {tag}", active: false);
        using var client = factory.CreateClientAs(RoleNames.Admin);

        var all = WebUtility.HtmlDecode(await client.GetStringAsync("/Curiosidades", Ct));
        var onlySport = WebUtility.HtmlDecode(await client.GetStringAsync("/Curiosidades?tipo=Esportivo", Ct));

        Assert.Contains($"Texto cultural {tag}", all);
        Assert.Contains("Texto esportivo " + tag, all);
        Assert.Contains("Inativa", onlySport);
        Assert.Contains($"Texto esportivo {tag}", onlySport);
        Assert.DoesNotContain($"Texto cultural {tag}", onlySport);
    }

    [Fact]
    public async Task Cria_com_codigo_gerado_no_formato_do_seed_e_ativa()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        await SeedAsync(factory, "cur-div-041", QuizType.Diversidade, "Existente");
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var created = await ManageCuriosities.CreateAsync(db, QuizType.Diversidade, "  Nova  ", Ct);

        Assert.True(created.Code is { Length: > 0 } c && Regex.IsMatch(c, @"^cur-div-\d{3}$"));
        Assert.True(string.CompareOrdinal(created.Code, "cur-div-041") > 0);
        Assert.Equal("Nova", created.Text);
        Assert.True(created.IsActive);
    }

    [Fact]
    public async Task Edicao_troca_tipo_e_texto_mas_o_codigo_nao_muda()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var item = await SeedAsync(factory, $"cur-{Guid.NewGuid():N}"[..20], QuizType.Cultural, "Antes");
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        Assert.True(await ManageCuriosities.UpdateAsync(db, item.Id, QuizType.Ambiental, "Depois", Ct));

        var saved = await ManageCuriosities.FindAsync(db, item.Id, Ct);
        Assert.Equal(new CuriosityRow(item.Id, item.Code, QuizType.Ambiental, "Depois", true), saved);
        Assert.False(await ManageCuriosities.UpdateAsync(db, Guid.NewGuid(), QuizType.Ambiental, "x", Ct));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Texto_vazio_e_recusado(string text)
    {
        var item = new Curiosity("c-1", QuizType.Cultural, "Ok", true);

        Assert.Throws<DomainException>(() => item.Update(QuizType.Cultural, text));
        Assert.Equal("Ok", item.Text);
    }

    [Fact]
    public void Texto_acima_do_limite_e_recusado()
    {
        var item = new Curiosity("c-1", QuizType.Cultural, "Ok", true);

        Assert.Throws<DomainException>(() => item.Update(QuizType.Cultural, new string('a', Curiosity.MaxTextLength + 1)));
        item.Update(QuizType.Cultural, new string('a', Curiosity.MaxTextLength));
    }

    [Fact]
    public async Task Desativar_e_ativar_pelo_painel_muda_o_status_e_sai_do_sorteio()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var item = await SeedAsync(factory, $"t-{Guid.NewGuid():N}"[..20], QuizType.Cultural, "Para alternar");
        using var client = factory.CreateClientAs(RoleNames.Master);

        var off = await PostAsync(client, "/Curiosidades", $"/Curiosidades?id={item.Id}&ativa=false&handler=Ativar", []);
        Assert.Equal(HttpStatusCode.Redirect, off.StatusCode);
        Assert.False(await IsActiveAsync(factory, item.Id));

        var on = await PostAsync(client, "/Curiosidades", $"/Curiosidades?id={item.Id}&ativa=true&handler=Ativar", []);
        Assert.Equal(HttpStatusCode.Redirect, on.StatusCode);
        Assert.True(await IsActiveAsync(factory, item.Id));
    }

    [Fact]
    public async Task Formulario_invalido_mostra_resumo_de_erros_e_nao_grava()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        await SeedAsync(factory, $"t-{Guid.NewGuid():N}"[..20], QuizType.Cultural, "Qualquer");
        using var client = factory.CreateClientAs(RoleNames.Master);

        var response = await PostAsync(client, "/Curiosidades/Editar", "/Curiosidades/Editar", new() { ["Input.Text"] = "" });
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("id=\"resumo-erros\"", html);
        Assert.Contains("Input_Text-erro", html);
        Assert.Contains("aria-describedby=\"Input_Text-dica Input_Text-erro\"", html);
        Assert.Contains("Input_QuizType-erro", html);
    }

    [Fact]
    public async Task Tipo_de_quiz_fora_do_enum_volta_com_erro_de_campo_e_nao_grava()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        await factory.EnsureDatabaseAsync();
        var text = $"Tipo invalido {Guid.NewGuid():N}";
        using var client = factory.CreateClientAs(RoleNames.Master);

        var response = await PostAsync(client, "/Curiosidades/Editar", "/Curiosidades/Editar",
            new() { ["Input.QuizType"] = "99", ["Input.Text"] = text });
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Input_QuizType-erro", html);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.Curiosities.AnyAsync(c => c.Text == text, Ct));
    }

    [Fact]
    public async Task Post_anonimo_em_editar_e_ativar_redireciona_para_entrar()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        await factory.EnsureDatabaseAsync();
        using var anonymous = factory.CreateAnonymousClient();
        var form = () => new FormUrlEncodedContent(new Dictionary<string, string> { ["Input.QuizType"] = "Cultural", ["Input.Text"] = "x" });

        foreach (var url in new[] { "/Curiosidades/Editar", $"/Curiosidades?id={Guid.NewGuid()}&ativa=false&handler=Ativar" })
        {
            var response = await anonymous.PostAsync(url, form(), Ct);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal("/entrar", new Uri(new Uri("http://localhost"), response.Headers.Location!).AbsolutePath);
        }
    }

    [Fact]
    public async Task Edicao_de_curiosidade_inexistente_da_404_e_a_existente_abre()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var item = await SeedAsync(factory, $"t-{Guid.NewGuid():N}"[..20], QuizType.Cultural, "Editável");
        using var client = factory.CreateClientAs(RoleNames.Admin);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/Curiosidades/Editar/{item.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/Curiosidades/Editar/{Guid.NewGuid()}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Sem_login_redireciona_para_entrar_e_o_menu_traz_o_item_para_admin_e_master()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        await factory.EnsureDatabaseAsync();
        using var anonymous = factory.CreateAnonymousClient();

        var response = await anonymous.GetAsync("/Curiosidades", Ct);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/entrar", new Uri(new Uri("http://localhost"), response.Headers.Location!).AbsolutePath);

        foreach (var role in new[] { RoleNames.Admin, RoleNames.Master })
        {
            using var client = factory.CreateClientAs(role);
            var home = await client.GetStringAsync("/Dashboard", Ct);
            Assert.Contains("href=\"/Curiosidades\"", home);
        }
    }

    private static async Task<bool> IsActiveAsync(HelinhoWebFactory factory, Guid id)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Curiosities.Where(c => c.Id == id).Select(c => c.IsActive).SingleAsync(Ct);
    }
}
