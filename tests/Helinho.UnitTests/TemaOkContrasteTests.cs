using System.Globalization;
using System.Text.RegularExpressions;

namespace Helinho.UnitTests;

/// <summary>Contraste AA (#343): a letra branca sobre <c>--ok</c> (<c>.rcard ol li.right b</c>, <c>.alt .key</c>, <c>.gq-alts li.right::before</c>) pede 4,5:1 em todo valor de <c>--ok</c> do tema e da prévia.</summary>
public partial class TemaOkContrasteTests
{
    public static TheoryData<string> Arquivos => new()
    {
        "src/Helinho.Web/wwwroot/css/theme.css",
        "docs/design/recreio/preview/recreio.css",
    };

    [Theory]
    [MemberData(nameof(Arquivos))]
    public void Letra_branca_sobre_ok_passa_AA(string relativo)
    {
        var css = File.ReadAllText(Path.Combine(RepoRoot(), relativo));
        var valores = OkDeclaracao().Matches(css);
        Assert.NotEmpty(valores);
        foreach (Match m in valores)
        {
            var ratio = 1.05 / (Luminance(Num(m, 1), Num(m, 2), Num(m, 3)) + 0.05);
            Assert.True(ratio >= 4.5, $"--ok {m.Value}: {ratio:0.00}:1 em {relativo}");
        }
    }

    [Fact]
    public void Calculo_reproduz_o_valor_antigo_medido_na_Issue()
        => Assert.Equal(3.7, Math.Round(1.05 / (Luminance(0.6, 0.16, 145) + 0.05), 1));

    [GeneratedRegex(@"--ok:\s*oklch\(\s*([\d.]+)\s+([\d.]+)\s+([\d.]+)\s*\)")]
    private static partial Regex OkDeclaracao();

    private static double Num(Match m, int g) => double.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "docs", "design"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Raiz do repositório não encontrada.");
    }

    /// <summary>Luminância relativa (WCAG) de uma cor oklch, via Oklab → sRGB linear.</summary>
    private static double Luminance(double lightness, double chroma, double hue)
    {
        var a = chroma * Math.Cos(hue * Math.PI / 180);
        var b = chroma * Math.Sin(hue * Math.PI / 180);
        var l = Math.Pow(lightness + 0.3963377774 * a + 0.2158037573 * b, 3);
        var m = Math.Pow(lightness - 0.1055613458 * a - 0.0638541728 * b, 3);
        var s = Math.Pow(lightness - 0.0894841775 * a - 1.291485548 * b, 3);
        double Clamp(double v) => Math.Clamp(v, 0, 1);
        var r = Clamp(4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s);
        var g = Clamp(-1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s);
        var bl = Clamp(-0.0041960863 * l - 0.7034186147 * m + 1.707614701 * s);
        return 0.2126 * r + 0.7152 * g + 0.0722 * bl;
    }
}
