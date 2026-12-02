using Helinho.Application.Abstractions;
using Helinho.Application.Painel;
using Helinho.Domain;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Helinho.Web.Pages.Alunos;

/// <summary>
/// Confirmação em página própria (sem script), aberta a administrador e master (política do painel). Só apaga com a
/// matrícula digitada; aluno de outra unidade é 404, igual a um id que não existe.
/// </summary>
public sealed class ExcluirModel(
    IAppDbContext db, ICurrentUser user, IStudentAccountEraser accounts, IClock clock, ILogger<ExcluirModel> logger) : PageModel
{
    public const string MismatchMessage = "A matrícula digitada não confere.";

    [BindProperty(SupportsGet = true)]
    public Guid Id { get; set; }

    [BindProperty]
    public string? Matricula { get; set; }

    public StudentToDelete Student { get; private set; } = null!;

    public bool Mismatch => !ModelState.IsValid;

    /// <summary>Administrador volta para a edição; master não edita aluno e volta para a lista.</summary>
    public string BackUrl => user.IsInRole(RoleNames.Admin) ? Url.Page("/Alunos/Editar", new { id = Id })! : Url.Page("/Alunos/Index")!;

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        await LoadAsync(cancellationToken) ? Page() : NotFound();

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        var outcome = await DeleteStudent.HandleAsync(db, user, accounts, Id, Matricula, cancellationToken);
        switch (outcome)
        {
            case DeleteStudentOutcome.Deleted:
                StudentDeletionAudit.Deleted(logger, Id, user.UserId, clock.UtcNow);
                TempData["Aviso"] = "Aluno excluído. O cadastro e todos os dados dele foram apagados.";
                return RedirectToPage("/Alunos/Index");
            case DeleteStudentOutcome.EnrollmentMismatch when await LoadAsync(cancellationToken):
                ModelState.AddModelError(nameof(Matricula), MismatchMessage);
                return Page();
            default:
                return NotFound();
        }
    }

    private async Task<bool> LoadAsync(CancellationToken cancellationToken)
    {
        if (await DeleteStudent.LoadAsync(db, user, Id, cancellationToken) is not { } student)
        {
            return false;
        }

        Student = student;
        return true;
    }
}

/// <summary>Auditoria da exclusão (LGPD, #373): só ids e data, nunca nome, matrícula ou dado do responsável.</summary>
internal static partial class StudentDeletionAudit
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Aluno {StudentId} excluído pelo usuário {UserId} em {DeletedAt}.")]
    public static partial void Deleted(ILogger logger, Guid studentId, Guid? userId, DateTimeOffset deletedAt);
}
