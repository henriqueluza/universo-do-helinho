using Helinho.Application.Abstractions;
using Helinho.Application.Painel;
using Helinho.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Helinho.Web.Pages.Missoes;

public sealed class CriarModel(IAppDbContext db) : PageModel
{
    [BindProperty]
    public EditarModel.InputModel Input { get; set; } = new() { Target = 3, RewardXp = 30 };

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        try
        {
            if (!await ManageDailyQuests.CreateAsync(db, Input.Title, Input.Target, Input.RewardXp, Input.QuizType, Input.Kind, cancellationToken))
            {
                ModelState.AddModelError("Input.Title", "Já existem três missões. Edite uma delas ou exclua antes de cadastrar outra.");
                return Page();
            }
        }
        catch (DomainException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            return Page();
        }

        TempData["Aviso"] = "Missão cadastrada.";
        return RedirectToPage("Index");
    }

    public string? Error(string field) => ModelState[$"Input.{field}"]?.Errors.FirstOrDefault()?.ErrorMessage;
}
