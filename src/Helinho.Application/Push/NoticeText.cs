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
    public const string Guidance = "Não escreva nome de aluno, notas nem dados pessoais. O recado aparece na tela bloqueada do aparelho, que pode ser compartilhado.";

    /// <summary>Normaliza em NFKC e apara; devolve o corpo pronto ou a mensagem para o campo (nunca as duas coisas).</summary>
    public static (string? Body, string? Error) Validate(string? raw)
    {
        // Antes de normalizar: o NFKC pode transformar caracteres de largura total (e quebras) em outros.
        var text = (raw ?? "").Normalize(NormalizationForm.FormKC).Trim();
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

        if (text.Any(c => CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.PrivateUse))
        {
            return (null, "O recado só pode ter letras, números e pontuação comuns.");
        }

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
