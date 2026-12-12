namespace Helinho.IntegrationTests;

public class HtmlSemTokenTests
{
    [Fact]
    public void Esvazia_o_valor_do_token_e_mantem_o_resto_do_html()
    {
        const string html = "<form><input name=\"__RequestVerificationToken\" type=\"hidden\" value=\"CfDJ8FMapaTQ\" /><input name=\"Mapa\" value=\"mapa\" /></form>";

        Assert.Equal("<form><input name=\"__RequestVerificationToken\" type=\"hidden\" value=\"\" /><input name=\"Mapa\" value=\"mapa\" /></form>", HtmlSemToken.Limpar(html));
    }
}
