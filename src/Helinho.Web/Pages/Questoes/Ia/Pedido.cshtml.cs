using Helinho.Application.Abstractions;
using Helinho.Application.Ai;
using Helinho.Domain.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace Helinho.Web.Pages.Questoes.Ia;

/// <summary>Um pedido em lote: "gerando", falha, vazio ou os cartões de revisão (ADR-0004 §15).</summary>
public sealed class PedidoModel(GetAiDraftJob getJob, ReviewAiDrafts review, IClock clock, IOptions<AiOptions> ai) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public Guid JobId { get; set; }

    public AiDraftJobView Job { get; private set; } = null!;

    public bool Demo => ai.Value.UsesFake;

    public bool InProgress => Job.Status is AiJobStatus.Pending or AiJobStatus.Processing;

    /// <summary>Recarrega sozinha por 2 minutos; depois disso fica só o link "Atualizar".</summary>
    public bool AutoRefresh => InProgress && clock.UtcNow - Job.CreatedAt < IaTexto.PollFor;

    /// <summary>Segundos que ainda faltam dos 2 minutos de acompanhamento, contados do pedido (o JavaScript usa para parar).</summary>
    public int PollSecondsLeft => (int)Math.Max(0, (IaTexto.PollFor - (clock.UtcNow - Job.CreatedAt)).TotalSeconds);

    public bool Slow => InProgress && !AutoRefresh;

    /// <summary>Resultado da última decisão (aprovar, descartar ou editar), mostrado uma vez depois do redirecionamento.</summary>
    [TempData]
    public string? Notice { get; set; }

    /// <summary>"ok" ou "warn": decide a cor do aviso.</summary>
    [TempData]
    public string? NoticeKind { get; set; }

    public Task<IActionResult> OnGetAsync(CancellationToken ct) => LoadAsync(ct);

    /// <summary>Acompanhamento com JavaScript (ADR-0004 §15): só estado e contadores, sem texto gerado.</summary>
    public async Task<IActionResult> OnGetStatusAsync(CancellationToken ct)
    {
        var result = await LoadAsync(ct);
        if (result is not PageResult)
        {
            return result;
        }

        Response.Headers.CacheControl = "no-store";
        return new JsonResult(new
        {
            status = Job.Status.ToString(),
            final = !InProgress,
            generated = Job.GeneratedCount,
            valid = Job.ValidCount,
            invalid = Job.InvalidCount,
            duplicate = Job.DuplicateCount,
        });
    }

    public async Task<IActionResult> OnPostAprovarAsync(Guid id, CancellationToken ct) =>
        await OutsideThisRequestAsync(id, ct) ?? Decided(await review.ApproveAsync(id, ct), "Sugestão aprovada. A questão já pode chegar ao jogo.");

    public async Task<IActionResult> OnPostDescartarAsync(Guid id, CancellationToken ct) =>
        await OutsideThisRequestAsync(id, ct) ?? Decided(await review.DiscardAsync(id, ct), "Sugestão descartada.");

    /// <summary>Quantas sugestões ainda esperam decisão: a ação "Aprovar todas" só aparece com duas ou mais.</summary>
    public int PendingCount => Job.Drafts.Count(d => d.Status == AiSuggestionStatus.Pending);

    /// <summary>"Aprovar todas": <paramref name="expected"/> é a quantidade que a pessoa viu na confirmação.</summary>
    public async Task<IActionResult> OnPostAprovarTodasAsync(int expected, CancellationToken ct)
    {
        var result = await review.ApproveAllAsync(JobId, expected, ct);
        switch (result.Status)
        {
            case AiBulkApprovalStatus.Disabled or AiBulkApprovalStatus.NotFound:
                return NotFound();
            case AiBulkApprovalStatus.Forbidden:
                return Forbid();
            case AiBulkApprovalStatus.Changed:
                (Notice, NoticeKind) = ("A lista mudou antes da confirmação e nenhuma sugestão foi aprovada. Confira as pendentes e tente de novo.", "warn");
                break;
            default:
                (Notice, NoticeKind) = (BulkMessage(result), result.Remaining == 0 ? "ok" : "warn");
                break;
        }

        return RedirectToPage(new { jobId = JobId });
    }

    private static string BulkMessage(AiBulkApproval r)
    {
        var approved = r.Approved == 1 ? "1 sugestão aprovada" : $"{r.Approved} sugestões aprovadas";
        if (r.Remaining == 0)
        {
            return $"{approved}. As questões já podem chegar ao jogo.";
        }

        var reasons = new List<string>();
        if (r.DuplicatesInDatabase > 0)
        {
            reasons.Add(r.DuplicatesInDatabase == 1 ? "1 repete uma questão que já existe" : $"{r.DuplicatesInDatabase} repetem questões que já existem");
        }

        if (r.DuplicatesInBatch > 0)
        {
            reasons.Add(r.DuplicatesInBatch == 1 ? "1 repete outra sugestão deste pedido aprovada agora" : $"{r.DuplicatesInBatch} repetem outras sugestões deste pedido aprovadas agora");
        }

        if (r.Invalid > 0)
        {
            reasons.Add(r.Invalid == 1 ? "1 tem conteúdo inválido" : $"{r.Invalid} têm conteúdo inválido");
        }

        var stayed = r.Remaining == 1 ? "1 ficou pendente" : $"{r.Remaining} ficaram pendentes";
        return $"{approved}; {stayed}: {string.Join(" e ", reasons)}. Edite ou descarte cada uma.";
    }

    /// <summary>O id da sugestão vem do formulário: só vale se for uma sugestão do pedido da URL. Senão, 404 e nada é decidido.</summary>
    private async Task<IActionResult?> OutsideThisRequestAsync(Guid id, CancellationToken ct)
    {
        var result = await getJob.HandleAsync(JobId, ct);
        return result.Status == GetAiDraftJobStatus.Forbidden ? Forbid()
            : result.Job?.Drafts.Any(d => d.Id == id) == true ? null : NotFound();
    }

    /// <summary>Traduz o resultado do caso de uso. Desligada vira 404; as demais voltam ao pedido com uma mensagem.</summary>
    private IActionResult Decided(AiDraftDecision decision, string done)
    {
        switch (decision.Status)
        {
            case AiDraftDecisionStatus.Disabled or AiDraftDecisionStatus.NotFound:
                return NotFound();
            case AiDraftDecisionStatus.Forbidden:
                return Forbid();
            case AiDraftDecisionStatus.Done:
                (Notice, NoticeKind) = (done, "ok");
                break;
            case AiDraftDecisionStatus.Duplicate:
                (Notice, NoticeKind) = ("Já existe uma questão com este enunciado neste tipo e faixa. Edite a sugestão ou descarte.", "warn");
                break;
            default:
                (Notice, NoticeKind) = ("Esta sugestão já foi revisada. A lista foi atualizada.", "warn");
                break;
        }

        return RedirectToPage(new { jobId = JobId });
    }

    /// <summary>Lê o pedido; o resultado é a página, 404 (desligada ou inexistente) ou 403.</summary>
    private async Task<IActionResult> LoadAsync(CancellationToken ct)
    {
        var result = await getJob.HandleAsync(JobId, ct);
        switch (result.Status)
        {
            case GetAiDraftJobStatus.Found:
                Job = result.Job!;
                return Page();
            case GetAiDraftJobStatus.Forbidden:
                return Forbid();
            default:
                return NotFound();
        }
    }

    /// <summary>"Pedir de novo": o formulário volta com os mesmos dados do pedido.</summary>
    public string AgainUrl()
    {
        var query = new Dictionary<string, string?>
        {
            ["tipo"] = Job.QuizType.ToString(),
            ["faixa"] = Job.AgeBand.ToString(),
            ["qtd"] = Job.RequestedCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["assunto"] = Job.Subject,
        };
        return QueryHelpers.AddQueryString("/Questoes/Ia", query);
    }
}
