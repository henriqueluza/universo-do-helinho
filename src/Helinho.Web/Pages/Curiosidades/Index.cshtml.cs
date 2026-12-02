using Helinho.Application.Abstractions;
using Helinho.Application.Painel;
using Helinho.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Helinho.Web.Pages.Curiosidades;

public sealed class IndexModel(IAppDbContext db) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public QuizType? Tipo { get; set; }

    [TempData]
    public string? Aviso { get; set; }

    public IReadOnlyList<CuriosityRow> Items { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken) =>
        Items = await ManageCuriosities.ListAsync(db, Tipo, cancellationToken);

    public async Task<IActionResult> OnPostAtivarAsync(Guid id, bool ativa, CancellationToken cancellationToken)
    {
        if (!await ManageCuriosities.SetActiveAsync(db, id, ativa, cancellationToken))
        {
            return NotFound();
        }

        Aviso = ativa ? "Curiosidade ativada." : "Curiosidade desativada.";
        return RedirectToPage(new { tipo = Tipo });
    }
}
