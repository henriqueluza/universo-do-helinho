using System.Globalization;
using Helinho.Application.Abstractions;
using Helinho.Application.LiveEvents;
using Helinho.Application.Painel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Helinho.Web.Pages.Desempenho;

public sealed class AlunoModel(IAppDbContext db, IClock clock) : PageModel
{
    // O código do selo (P22) é o identificador de arte. Entregues: conquistado (4 selos) e bloqueado (2 selos).
    private static readonly Dictionary<string, int> UnlockedArt = new(StringComparer.Ordinal)
    {
        ["amigo-da-natureza"] = 101,
        ["curioso-do-mes"] = 101,
        ["leitor-da-lia"] = 101,
        ["cem-perguntas"] = 109,
    };

    private static readonly Dictionary<string, int> LockedArt = new(StringComparer.Ordinal)
    {
        ["nivel-10"] = 101,
        ["visitou-o-atelie"] = 101,
    };

    [BindProperty(SupportsGet = true)]
    public Guid Id { get; set; }

    public StudentPerformance Student { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        // Aluno de outra unidade não passa pelo filtro global: 404, igual a um id que não existe.
        var found = await StudentPerformanceQueries.GetAsync(db, clock, Id, cancellationToken);
        if (found is null)
        {
            return NotFound();
        }

        Student = found;
        return Page();
    }

    /// <summary>Arte do selo pelo código e pelo estado, ou null (a tela mostra o ícone de estrela). Largura sempre 96.</summary>
    public static (string Src, int Height)? BadgeImage(string code, bool unlocked) =>
        unlocked
            ? UnlockedArt.TryGetValue(code, out var h) ? ($"/img/selo-{code}.webp", h) : null
            : LockedArt.TryGetValue(code, out var l) ? ($"/img/selo-{code}-locked.webp", l) : null;

    /// <summary>Texto alternativo: título e estado.</summary>
    public static string BadgeAlt(string title, bool unlocked) =>
        $"Selo {title}: {(unlocked ? "conquistado" : "ainda não conquistado")}";

    /// <summary>Iniciais do avatar: primeiro caractere visível (grafema) do primeiro e do último nome.</summary>
    public static string Initials(string fullName)
    {
        var parts = fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length switch
        {
            0 => "?",
            1 => StringInfo.GetNextTextElement(parts[0]).ToUpperInvariant(),
            _ => string.Concat(StringInfo.GetNextTextElement(parts[0]), StringInfo.GetNextTextElement(parts[^1])).ToUpperInvariant(),
        };
    }

    /// <summary>Preenchimento da barra de nível (0 a 100); o valor também aparece em texto na ficha.</summary>
    public static int XpPercent(int xp, int nextLevelXp) => nextLevelXp <= 0 ? 0 : Math.Clamp(100 * xp / nextLevelXp, 0, 100);

    /// <summary>Aproveitamento de um tipo de quiz (0 a 100); a tela mostra o número em texto ao lado da barra.</summary>
    public static int CorrectPercent(int answered, int correct) => answered <= 0 ? 0 : Math.Clamp(100 * correct / answered, 0, 100);

    /// <summary>Data de desbloqueio no fuso de Brasília (as datas são gravadas em UTC).</summary>
    public static string UnlockedOn(DateTimeOffset unlockedAt) =>
        BrasiliaTime.ToLocal(unlockedAt).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
}
