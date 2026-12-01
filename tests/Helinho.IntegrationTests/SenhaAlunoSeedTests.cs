using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;

namespace Helinho.IntegrationTests;

/// <summary>Issue #115: a senha dos alunos do seed (entregue ao jogo) não abre o painel como master.</summary>
[Collection(PostgresCollection.Name)]
public class SenhaAlunoSeedTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<HttpResponseMessage> PanelLoginAsync(HttpClient client, string user, string password)
    {
        var html = await (await client.GetAsync("/entrar", Ct)).Content.ReadAsStringAsync(Ct);
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        return await client.PostAsync("/entrar", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Input.UserName"] = user,
            ["Input.Password"] = password,
            ["__RequestVerificationToken"] = token,
        }), Ct);
    }

    [Fact]
    public async Task Com_senha_de_aluno_o_aluno_entra_na_api_e_essa_senha_nao_abre_o_painel_como_master()
    {
        // Senhas geradas na hora: nenhuma senha fixa em teste.
        var seedPassword = $"{Guid.NewGuid():N}Aa1!";
        var studentPassword = $"{Guid.NewGuid():N}Bb2!";
        await using var factory = new HelinhoWebFactory(postgres, seedPassword, realCookieAuth: true, studentSeedPassword: studentPassword);
        await factory.EnsureDatabaseAsync();

        using var api = factory.CreateAnonymousClient();
        var studentWithStudentPassword = await api.PostAsJsonAsync("/api/login", new { username = "aluno01", password = studentPassword }, Ct);
        var studentWithPanelPassword = await api.PostAsJsonAsync("/api/login", new { username = "aluno01", password = seedPassword }, Ct);

        Assert.Equal(HttpStatusCode.OK, studentWithStudentPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, studentWithPanelPassword.StatusCode);

        using var refusedClient = factory.CreateAnonymousClient();
        var refused = await PanelLoginAsync(refusedClient, "master", studentPassword);
        using var acceptedClient = factory.CreateAnonymousClient();
        var accepted = await PanelLoginAsync(acceptedClient, "master", seedPassword);

        Assert.NotEqual(HttpStatusCode.Redirect, refused.StatusCode);
        Assert.Contains("Usuário ou senha inválidos.", WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync(Ct)));
        Assert.Equal(HttpStatusCode.Redirect, accepted.StatusCode);
    }
}
