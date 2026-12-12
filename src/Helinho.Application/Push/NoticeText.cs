using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Helinho.Domain.Entities;

namespace Helinho.Application.Push;

/// <summary>
/// Regras do texto do aviso manual (ADR-0010 §7). É defesa em profundidade e pode ser contornada (número por extenso,
/// homóglifos): os controles reais são o atraso cancelável e a autoria. Texto puro, sem link, e-mail, telefone nem matrícula.
/// </summary>
public static partial class NoticeText
{
    private const int RawMax = 4 * PushNotice.BodyMax;
    private const string InvalidChars = "O recado só pode ter letras, números e pontuação comuns.";

    public const string Guidance = "Não escreva nome de aluno, notas nem dados pessoais. O recado aparece na tela bloqueada do aparelho, que pode ser compartilhado.";

    /// <summary>Normaliza em NFKC e apara; devolve o corpo pronto ou a mensagem para o campo (nunca as duas coisas).</summary>
    public static (string? Body, string? Error) Validate(string? raw)
    {
        // Teto sobre o texto bruto, antes de normalizar: o NFKC pode expandir (ligaduras viram várias letras), mas não em 4x.
        if ((raw?.Length ?? 0) > RawMax)
        {
            return (null, $"O recado deve ter até {PushNotice.BodyMax} caracteres.");
        }

        string text;
        try
        {
            // Antes de validar: o NFKC pode transformar caracteres de largura total (e quebras) em outros.
            text = (raw ?? "").Normalize(NormalizationForm.FormKC).Trim();
        }
        catch (ArgumentException)
        {
            return (null, InvalidChars); // par substituto solto (UTF-16 inválido): o NFKC não aceita
        }

        if (text.Length == 0)
        {
            return (null, "Escreva o recado.");
        }

        if (text.Length > PushNotice.BodyMax)
        {
            return (null, $"O recado deve ter até {PushNotice.BodyMax} caracteres.");
        }

        if (text.Contains('\n') || text.Contains('\r'))
        {
            return (null, "O recado deve ter uma linha só, sem quebra de linha.");
        }

        // Runas, não char: as tags U+E0000 (Cf) e o uso privado dos planos 15 e 16 (Co) são pares substitutos em UTF-16.
        // Os separadores de linha e de parágrafo (U+2028 e U+2029) quebram a linha na tela bloqueada, como o \n.
        if (text.EnumerateRunes().Any(r => Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.PrivateUse or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
        {
            return (null, InvalidChars);
        }

        try
        {
            return Check(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return (null, InvalidChars); // texto que custa caro para conferir é recusado
        }
    }

    private static (string? Body, string? Error) Check(string text)
    {
        if (Link().IsMatch(text))
        {
            return (null, "O recado não pode ter link.");
        }

        if (text.Contains('@'))
        {
            return (null, "O recado não pode ter e-mail nem arroba.");
        }

        return Digits().IsMatch(text) || Phone().IsMatch(text)
            ? (null, "O recado não pode ter telefone nem sequência de 5 ou mais números.")
            : (text, null);
    }

    [GeneratedRegex(@"http|www\.|[\p{L}\p{Nd}-]+\.\p{L}{2,6}(?!\p{L})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex Link();

    [GeneratedRegex(@"\p{Nd}{5,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex Digits();

    /// <summary>Oito números ou mais, mesmo com um espaço, ponto, hífen ou parêntese entre eles: "(19) 9999-9999".</summary>
    [GeneratedRegex(@"\p{Nd}(?:[\s().+-]?\p{Nd}){7,}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex Phone();
}
