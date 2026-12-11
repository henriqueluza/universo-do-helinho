using System.Net;
using System.Text.RegularExpressions;
using Helinho.Application.Abstractions;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Helinho.IntegrationTests;

/// <summary>Issue #458: tela /Avisos (ADR-0010 §7), acesso e IDOR. Um host só para a classe (muitos hosts esgotam inotify no CI).</summary>
[Collection(PostgresCollection.Name)]
public sealed partial class AvisosTests(PostgresFixture postgres) : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 13, 0, 0, TimeSpan.Zero); // 10h em Brasília
    private HelinhoWebFactory _factory = null!;
    private Guid _unitA;
    private Guid _unitB;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _factory = new HelinhoWebFactory(postgres, clock: new FixedClock());
        await _factory.EnsureDatabaseAsync();
        await using var scope = _factory.Services.CreateAsyncScope();
        var units = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Units.IgnoreQueryFilters().OrderBy(u => u.Name).Take(2).ToListAsync(Ct);
        (_unitA, _unitB) = (units[0].Id, units[1].Id);
    }

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private async Task ResetAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.PushNotices.ExecuteDeleteAsync(Ct);
        await db.QueueJobs.ExecuteDeleteAsync(Ct);
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, params (string Key, string Value)[] fields)
    {
        var token = Token().Match(await client.GetStringAsync("/Avisos", Ct)).Groups[1].Value;
        var form = new Dictionary<string, string> { ["__RequestVerificationToken"] = token };
        foreach (var (key, value) in fields)
        {
            form[key] = value;
        }

        return await client.PostAsync(url, new FormUrlEncodedContent(form), Ct);
    }

    private async Task<List<PushNotice>> NoticesAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().PushNotices.IgnoreQueryFilters().AsNoTracking().OrderBy(n => n.CreatedAt).ToListAsync(Ct);
    }

    [Theory]
    [InlineData("/Avisos")]
    public async Task Sem_login_redireciona_e_aluno_nunca_entra(string url)
    {
        using var anonymous = _factory.CreateAnonymousClient();
        using var student = _factory.CreateClientAs(RoleNames.Student, _unitA);

        Assert.Equal(HttpStatusCode.Redirect, (await anonymous.GetAsync(url, Ct)).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await student.GetAsync(url, Ct)).StatusCode);
    }

    [Fact]
    public async Task Master_ve_a_tela_com_o_formulario_o_seletor_de_unidade_e_o_menu()
    {
        await ResetAsync();
        using var client = _factory.CreateFormClientAs(RoleNames.Master);

        var html = WebUtility.HtmlDecode(await client.GetStringAsync("/Avisos", Ct));

        Assert.Contains("Enviar recado", html, StringComparison.Ordinal);
        Assert.Contains("Todas as unidades", html, StringComparison.Ordinal);
        Assert.Contains("Não escreva nome de aluno, notas nem dados pessoais", html, StringComparison.Ordinal);
        Assert.Contains("id=\"avisos-vazio\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/Avisos\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("style=", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onchange", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Administrador_envia_para_a_propria_unidade_mesmo_com_outra_no_formulario()
    {
        await ResetAsync();
        using var client = _factory.CreateFormClientAs(RoleNames.Admin, _unitA);

        var response = await PostAsync(client, "/Avisos", ("Input.UnitId", _unitB.ToString()), ("Input.Body", "Oficina de robótica amanhã!"));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var notice = Assert.Single(await NoticesAsync());
        Assert.Equal(_unitA, notice.UnitId);
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 13, 5, 0, TimeSpan.Zero), notice.SendAt);
        var html = WebUtility.HtmlDecode(await client.GetStringAsync("/Avisos", Ct));
        Assert.Contains("Oficina de robótica amanhã!", html, StringComparison.Ordinal);
        Assert.Contains("Agendado", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Texto_invalido_volta_com_a_mensagem_no_campo_e_nao_grava()
    {
        await ResetAsync();
        using var client = _factory.CreateFormClientAs(RoleNames.Admin, _unitA);

        var response = await PostAsync(client, "/Avisos", ("Input.Body", "Fale com 19 99999 9999"));
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("id=\"Input_Body-erro\"", html, StringComparison.Ordinal);
        Assert.Contains("aria-invalid=\"true\"", html, StringComparison.Ordinal);
        Assert.Empty(await NoticesAsync());
    }

    [Fact]
    public async Task Post_sem_antiforgery_e_recusado()
    {
        await ResetAsync();
        using var client = _factory.CreateFormClientAs(RoleNames.Admin, _unitA);

        var response = await client.PostAsync("/Avisos", new FormUrlEncodedContent(new Dictionary<string, string> { ["Input.Body"] = "Sem token" }), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await NoticesAsync());
    }

    [Fact]
    public async Task Terceiro_aviso_do_dia_na_unidade_e_recusado_com_mensagem()
    {
        await ResetAsync();
        using var client = _factory.CreateFormClientAs(RoleNames.Admin, _unitA);
        await PostAsync(client, "/Avisos", ("Input.Body", "Primeiro recado"));
        await PostAsync(client, "/Avisos", ("Input.Body", "Segundo recado"));

        var html = WebUtility.HtmlDecode(await (await PostAsync(client, "/Avisos", ("Input.Body", "Terceiro recado"))).Content.ReadAsStringAsync(Ct));

        Assert.Contains("até 2 recados por dia", html, StringComparison.Ordinal);
        Assert.Equal(2, (await NoticesAsync()).Count);
    }

    [Fact]
    public async Task Idor_administrador_nao_ve_nem_cancela_aviso_de_outra_unidade_nem_o_de_todas()
    {
        await ResetAsync();
        using var master = _factory.CreateFormClientAs(RoleNames.Master);
        using var adminA = _factory.CreateFormClientAs(RoleNames.Admin, _unitA);
        using var adminB = _factory.CreateFormClientAs(RoleNames.Admin, _unitB);
        await PostAsync(adminA, "/Avisos", ("Input.Body", "Segredo da unidade A"));
        await PostAsync(master, "/Avisos", ("Input.Body", "Recado para todas"));
        var notices = await NoticesAsync();

        var html = WebUtility.HtmlDecode(await adminB.GetStringAsync("/Avisos", Ct));
        Assert.DoesNotContain("Segredo da unidade A", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Recado para todas", html, StringComparison.Ordinal);
        foreach (var notice in notices)
        {
            var response = await PostAsync(adminB, $"/Avisos?handler=Cancelar&id={notice.Id}");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        Assert.All(await NoticesAsync(), n => Assert.Null(n.CancelledAt));
        // Outro administrador da mesma unidade e o master cancelam: o do outro lado vale para o autor.
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(_factory.CreateFormClientAs(RoleNames.Admin, _unitA), $"/Avisos?handler=Cancelar&id={notices[0].Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(master, $"/Avisos?handler=Cancelar&id={notices[1].Id}")).StatusCode);
        Assert.All(await NoticesAsync(), n => Assert.NotNull(n.CancelledAt));
    }

    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => Now;
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex Token();
}
