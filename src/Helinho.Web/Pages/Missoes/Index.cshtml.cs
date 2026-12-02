using Helinho.Application.Abstractions;
using Helinho.Application.Painel;
using Helinho.Domain;
using Helinho.Web.Painel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Helinho.Web.Pages.Missoes;

public sealed class IndexModel(IAppDbContext db) : PageModel
{
    public IReadOnlyList<QuestRow> Quests { get; private set; } = [];

    public bool CanCreate => Quests.Count < Helinho.Domain.Entities.DailyQuest.MaxCount;

    [TempData]
    public string? Aviso { get; set; }

    public async Task OnGetAsync(CancellationToken cancellationToken) =>
        Quests = await ManageDailyQuests.ListAsync(db, cancellationToken);

    public static string TypeLabel(QuizType? type) => type is { } t ? TemaQuiz.Of(t).Nome : "Genérica";
}
