using System.ComponentModel.DataAnnotations;
using Helinho.Application.Abstractions;
using Helinho.Application.Painel;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Helinho.Web.Pages.Curiosidades;

public sealed class EditarModel(IAppDbContext db) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = new();

    public Guid? Id { get; private set; }

    public string? Code { get; private set; }

    public sealed class InputModel
    {
        [Required(ErrorMessage = "Escolha o tipo de quiz.")]
        [EnumDataType(typeof(QuizType), ErrorMessage = "Escolha um tipo de quiz válido.")]
        public QuizType? QuizType { get; set; }

        [Required(ErrorMessage = "Escreva a curiosidade.")]
        [StringLength(Curiosity.MaxTextLength, ErrorMessage = "A curiosidade deve ter no máximo 500 caracteres.")]
        public string Text { get; set; } = "";
    }

    public async Task<IActionResult> OnGetAsync(Guid? id, CancellationToken cancellationToken)
    {
        if (id is null)
        {
            return Page();
        }

        var row = await ManageCuriosities.FindAsync(db, id.Value, cancellationToken);
        if (row is null)
        {
            return NotFound();
        }

        (Id, Code) = (row.Id, row.Code);
        Input = new InputModel { QuizType = row.QuizType, Text = row.Text };
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid? id, CancellationToken cancellationToken)
    {
        Id = id;
        if (!ModelState.IsValid)
        {
            return Page();
        }

        try
        {
            if (id is null)
            {
                await ManageCuriosities.CreateAsync(db, Input.QuizType!.Value, Input.Text, cancellationToken);
            }
            else if (!await ManageCuriosities.UpdateAsync(db, id.Value, Input.QuizType!.Value, Input.Text, cancellationToken))
            {
                return NotFound();
            }
        }
        catch (DomainException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            return Page();
        }

        TempData["Aviso"] = id is null ? "Curiosidade criada." : "Curiosidade salva.";
        return RedirectToPage("Index");
    }

    public string? Error(string field) => ModelState[$"Input.{field}"]?.Errors.FirstOrDefault()?.ErrorMessage;
}
