using System.Text.RegularExpressions;

namespace Helinho.IntegrationTests;

/// <summary>
/// Esvazia o valor do token antiforgery antes de asserções negativas sobre o HTML (#504).
/// O token é aleatório (base64url) e pode conter, por acaso, o termo procurado sem diferenciar
/// maiúsculas, como "FMapaTQ". O campo continua no HTML, só sem valor.
/// </summary>
public static partial class HtmlSemToken
{
    public static string Limpar(string html) =>
        TokenInput().Replace(html, tag => ValorAtributo().Replace(tag.Value, "value=\"\""));

    [GeneratedRegex("<input\\b[^>]*__RequestVerificationToken[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex TokenInput();

    [GeneratedRegex("\\bvalue=\"[^\"]*\"", RegexOptions.IgnoreCase)]
    private static partial Regex ValorAtributo();
}
