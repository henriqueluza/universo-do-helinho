using Helinho.Application.Abstractions;
using Helinho.Application.Painel;
using Helinho.Application.Push;
using Helinho.Domain;
using Helinho.Application.LiveEvents;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Web.Pages.Avisos;

/// <summary>Avisos manuais do painel (ADR-0010 §7). A regra fica em <see cref="CreateNotice"/> e <see cref="CancelNotice"/>.</summary>
public sealed class IndexModel(
    IAppDbContext db, IJobQueue queue, ICurrentUser user, IClock clock, IPushAvailability push, IAuthorNames authors,
    INoticeDeliveries deliveries) : PageModel
{
    public IReadOnlyList<NoticeRow> Rows { get; private set; } = [];

    public NoticeAudience Audience { get; private set; } = new(0, new Dictionary<Guid, int>());

    public IReadOnlyList<UnitOption> Units { get; private set; } = [];

    [BindProperty]
    public NoticeInput Input { get; set; } = new();

    [TempData]
    public string? Saved { get; set; }

    [TempData]
    public string? Failed { get; set; }

    public bool Enabled => push.IsEnabled;

    public bool IsMaster => user.IsInRole(RoleNames.Master);

    /// <summary>Nome da unidade do administrador (a que recebe o recado); o master escolhe no formulário.</summary>
    public string? OwnUnit { get; private set; }

    public async Task OnGetAsync(CancellationToken ct) => await LoadAsync(ct);

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        var result = await CreateNotice.HandleAsync(db, queue, user, clock, push, Input.UnitId, Input.Body, ct);
        switch (result.Status)
        {
            case NoticeStatus.Done:
                Saved = $"Recado agendado para {BrasiliaTime.ToLocal(result.SendAt!.Value):dd/MM 'às' HH:mm}. Até lá, dá para cancelar na lista.";
                return RedirectToPage();
            case NoticeStatus.Forbidden:
                return Forbid();
            case NoticeStatus.Invalid:
                ModelState.AddModelError($"{nameof(Input)}.{nameof(NoticeInput.Body)}", result.Message!);
                break;
            default:
                Failed = result.Message;
                break;
        }

        await LoadAsync(ct);
        return Page();
    }

    public async Task<IActionResult> OnPostCancelarAsync(Guid id, CancellationToken ct)
    {
        var result = await CancelNotice.HandleAsync(db, queue, user, clock, id, ct);
        switch (result.Status)
        {
            case NoticeStatus.Done:
                Saved = "Recado cancelado. Ele não vai sair.";
                break;
            case NoticeStatus.Forbidden:
                return Forbid();
            case NoticeStatus.NotFound:
                return NotFound();
            default:
                Failed = result.Message;
                break;
        }

        return RedirectToPage();
    }

    /// <summary>Título fixo que o aparelho mostra (ADR-0010 §5); o corpo é o que o painel escreveu.</summary>
    public static string Title(bool allUnits) => PushRules.NoticeTitle(allUnits);

    public static (string Css, string Text) Badge(NoticeState state) => state switch
    {
        NoticeState.Scheduled => ("tag-warn", "Agendado"),
        NoticeState.Sending => ("tag-warn", "Saindo"),
        NoticeState.Sent => ("tag-ok", "Enviado"),
        NoticeState.Partial => ("tag-warn", "Enviado em parte"),
        NoticeState.Failed => ("tag-bad", "Não entregue"),
        NoticeState.NoRecipients => ("tag-neutral", "Sem aparelhos"),
        _ => ("tag-neutral", "Cancelado"),
    };

    private async Task LoadAsync(CancellationToken ct)
    {
        Rows = await ListNotices.HandleAsync(db, clock, user, authors, deliveries, ct);
        Audience = await NoticeAudience.CountAsync(db, ct);
        Units = await db.Units.AsNoTracking().Where(u => IsMaster || u.Id == user.UnitId)
            .OrderBy(u => u.Name).Select(u => new UnitOption(u.Id, u.Name)).ToListAsync(ct);
        OwnUnit = IsMaster ? null : (Units.Count > 0 ? Units[0].Name : null);
    }

    public sealed class NoticeInput
    {
        public Guid? UnitId { get; set; }

        public string? Body { get; set; }
    }
}
