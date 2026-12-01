using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;

namespace Helinho.IntegrationTests;

/// <summary>Issue #115: a senha dos alunos do seed (entregue ao jogo) não abre o painel como master.</summary>
[Collection(PostgresCollection.Name)]
public class SenhaAlunoSeedTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(HttpStatusCode Status, string Body)> PanelLoginAsync(HelinhoWebFactory factory, string user, string password)
    {
        using var client = factory.CreateAnonymousClient();
        var html = await (await client.GetAsync("/entrar", Ct)).Content.ReadAsStringAsync(Ct);
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        var response = await client.PostAsync("/entrar", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["Input.UserName"] = user, ["Input.Password"] = password, ["__RequestVerificationToken"] = token }), Ct);
        return (response.StatusCode, WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct)));
    }

    [Fact]
    public async Task Com_senha_de_aluno_o_aluno_entra_na_api_e_essa_senha_nao_abre_o_painel_como_master()
    {
        var seedPassword = $"{Guid.NewGuid():N}Aa1!"; // senhas geradas na hora: nenhuma senha fixa em teste
        var studentPassword = $"{Guid.NewGuid():N}Bb2!";
        await using var factory = new HelinhoWebFactory(postgres, seedPassword, realCookieAuth: true, studentSeedPassword: studentPassword);
        await factory.EnsureDatabaseAsync();

        using var api = factory.CreateAnonymousClient();
        var studentWithStudentPassword = await api.PostAsJsonAsync("/api/login", new { username = "aluno01", password = studentPassword }, Ct);
        var studentWithPanelPassword = await api.PostAsJsonAsync("/api/login", new { username = "aluno01", password = seedPassword }, Ct);

        Assert.Equal(HttpStatusCode.OK, studentWithStudentPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, studentWithPanelPassword.StatusCode);
        var refused = await PanelLoginAsync(factory, "master", studentPassword);
        var accepted = await PanelLoginAsync(factory, "master", seedPassword);

        Assert.NotEqual(HttpStatusCode.Redirect, refused.Status);
        Assert.Contains("Usuário ou senha inválidos.", refused.Body);
        Assert.Equal(HttpStatusCode.Redirect, accepted.Status);
        Assert.Equal(HttpStatusCode.Redirect, (await PanelLoginAsync(factory, "admin.norte", seedPassword)).Status);
    }
}
