using System.ComponentModel.DataAnnotations;
using Helinho.Application.Abstractions;
using Helinho.Application.Ai;
using Helinho.Application.Questions;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace Helinho.Web.Pages.Questoes;

public sealed class EditarModel(IAppDbContext db, IClock clock, SuggestSingleDraft suggest, IOptions<AiOptions> ai) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public Guid? Id { get; set; }

    /// <summary>Pedido avulso que gerou o texto sugerido (campo oculto). Com ele, ao salvar, a questão nasce com origem IA.</summary>
    [BindProperty]
    public Guid? AiJobId { get; set; }

    /// <summary>Confirmação de que a sugestão pode trocar o que a pessoa já escreveu (ADR-0004 §15).</summary>
    [BindProperty]
    public bool Substituir { get; set; }

    /// <summary>Assunto opcional do "Sugerir" (ADR-0004 §15). Fica fora de <see cref="Input"/>: não faz parte da questão.</summary>
    [BindProperty]
    public string? Subject { get; set; }

    /// <summary>O "Sugerir" só existe ao criar e com a IA ligada (ADR-0004 §14).</summary>
    public bool AiEnabled => Id is null && ai.Value.IsEnabled;

    public bool AiDemo => ai.Value.UsesFake;

    public AiState AiState { get; private set; }

    public string? AiMessage { get; private set; }

    [BindProperty]
    public QuestionInput Input { get; set; } = new();

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        if (Id is null)
        {
            return Page();
        }

        var q = await GetQuestion.HandleAsync(db, Id.Value, ct);
        if (q is null)
        {
            return NotFound();
        }

        Input = new QuestionInput
        {
            QuizType = q.QuizType,
            AgeBand = q.AgeBand,
            Statement = q.Statement,
            Explanation = q.Explanation,
            OptionA = q.Options[0],
            OptionB = q.Options[1],
            OptionC = q.Options[2],
            OptionD = q.Options[3],
            Correct = q.CorrectIndex,
        };
        return Page();
    }

    /// <summary>
    /// "Sugerir" (ADR-0004 §15): pede uma sugestão e devolve o formulário preenchido. Nunca salva. Se a pessoa já escreveu
    /// algo, não troca nada sem a confirmação; em falha, o que ela escreveu continua intacto.
    /// </summary>
    public async Task<IActionResult> OnPostSugerirAsync(CancellationToken ct)
    {
        if (!AiEnabled)
        {
            return NotFound();
        }

        ModelState.Clear();
        var wantsJson = Request.Headers.Accept.Any(a => a?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true);
        var result = await RunSugerirAsync(ct);
        if (result is not null)
        {
            return result;
        }

        return wantsJson ? SugerirJson() : Page();
    }

    /// <summary>Resposta JSON do "Sugerir" com JavaScript: o estado e, só quando preenchido, os campos. Nunca em cache.</summary>
    private JsonResult SugerirJson()
    {
        Response.Headers.CacheControl = "no-store";
        var filled = AiState == AiState.Filled;
        return new JsonResult(new
        {
            state = AiState.ToString(),
            message = AiMessage,
            errors = ModelState.Where(e => e.Value!.Errors.Count > 0).Select(e => e.Value!.Errors[0].ErrorMessage).ToArray(),
            aiJobId = filled ? AiJobId : null,
            draft = filled
                ? new
                {
                    statement = Input.Statement,
                    explanation = Input.Explanation,
                    options = new[] { Input.OptionA, Input.OptionB, Input.OptionC, Input.OptionD },
                    correct = Input.Correct,
                }
                : null,
        });
    }

    /// <returns>Um resultado que encerra a requisição (404/403), ou <c>null</c> para seguir com o estado preenchido.</returns>
    private async Task<IActionResult?> RunSugerirAsync(CancellationToken ct)
    {
        if (Input.QuizType is null || Input.AgeBand is null)
        {
            if (Input.QuizType is null)
            {
                ModelState.AddModelError("Input.QuizType", "Escolha o tipo de quiz para pedir a sugestão.");
            }

            if (Input.AgeBand is null)
            {
                ModelState.AddModelError("Input.AgeBand", "Escolha a faixa etária para pedir a sugestão.");
            }

            return null;
        }

        if (HasText() && !Substituir)
        {
            AiState = AiState.Confirm;
            return null;
        }

        SuggestSingleDraftResult result;
        try
        {
            result = await suggest.HandleAsync(Input.QuizType.Value, Input.AgeBand.Value, Subject, ct);
        }
        catch (DomainException e)
        {
            // Assunto recusado (longo, com cara de contato ou documento): a mensagem não repete o que foi digitado.
            AiState = AiState.Failed;
            AiMessage = e.Message;
            return null;
        }

        switch (result)
        {
            case { Status: SuggestSingleDraftStatus.Disabled }:
                return NotFound();
            case { Status: SuggestSingleDraftStatus.Forbidden }:
                return Forbid();
            case { Status: SuggestSingleDraftStatus.Suggested, Draft: { } draft, JobId: { } jobId }:
                Input.Statement = draft.Statement;
                Input.Explanation = draft.Explanation;
                Input.OptionA = draft.Options[0];
                Input.OptionB = draft.Options[1];
                Input.OptionC = draft.Options[2];
                Input.OptionD = draft.Options[3];
                Input.Correct = draft.CorrectIndex;
                AiJobId = jobId;
                AiState = AiState.Filled;
                break;
            default:
                AiState = AiState.Failed;
                AiMessage = Message(result);
                break;
        }

        return null;
    }

    private bool HasText() =>
        new[] { Input.Statement, Input.Explanation, Input.OptionA, Input.OptionB, Input.OptionC, Input.OptionD }.Any(t => !string.IsNullOrWhiteSpace(t));

    /// <summary>Mensagem para a pessoa, por código fechado (ADR-0004 §15), sem jargão e sem detalhe do provedor.</summary>
    public static string Message(SuggestSingleDraftResult result) => result.Status switch
    {
        SuggestSingleDraftStatus.Rejected => "A sugestão veio com problema e foi descartada. Tente de novo.",
        SuggestSingleDraftStatus.QuotaExceeded when result.Quota?.Global == true => "O limite diário de sugestões da IA foi atingido. Tente mais tarde.",
        SuggestSingleDraftStatus.QuotaExceeded => "Você chegou ao limite de sugestões da IA por hoje. Tente mais tarde.",
        _ => result.FailureReason switch
        {
            AiFailureCodes.Timeout => "A IA demorou para responder. Tente de novo.",
            "ai_unavailable" or "ai_rate_limited" => "A IA está indisponível agora. Tente mais tarde.",
            "ai_refused" => "A IA não gerou uma sugestão desta vez. Tente de novo.",
            "ai_invalid_output" => "A sugestão veio com problema e foi descartada. Tente de novo.",
            "ai_misconfigured" => "A IA não está configurada. Avise o responsável técnico.",
            _ => "Não foi possível pedir a sugestão agora. Tente mais tarde.",
        },
    };

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (ModelState.IsValid)
        {
            try
            {
                var i = Input;
                string?[] options = [i.OptionA, i.OptionB, i.OptionC, i.OptionD];
                var fromAi = false;
                Guid? saved;
                if (Id is null)
                {
                    // Questão nova: com o pedido do "Sugerir" (campo oculto), a origem é IA; sem ele ou com valor que não serve, equipe.
                    var created = await suggest.SaveAsync(AiJobId, i.QuizType!.Value, i.AgeBand!.Value, i.Statement, i.Explanation, options, i.Correct, ct);
                    saved = created.QuestionId;
                    fromAi = created.Origin == QuestionOrigin.Ai;
                }
                else
                {
                    saved = await SaveQuestion.HandleAsync(db, Id, i.QuizType!.Value, i.AgeBand!.Value, i.Statement, i.Explanation, options, i.Correct, ct, clock.UtcNow);
                }

                if (saved is null)
                {
                    return NotFound();
                }

                TempData["Saved"] = Id is not null ? "Questão salva e devolvida a rascunho."
                    : fromAi ? "Questão criada como rascunho, com origem IA." : "Questão criada como rascunho.";
                return RedirectToPage("Index");
            }
            catch (DomainException e)
            {
                ModelState.AddModelError(string.Empty, e.Message);
            }
        }

        return Page();
    }

    public sealed class QuestionInput
    {
        [Required(ErrorMessage = "Escolha o tipo de quiz.")]
        public QuizType? QuizType { get; set; }

        [Required(ErrorMessage = "Escolha a faixa etária.")]
        public AgeBand? AgeBand { get; set; }

        [Required(ErrorMessage = "Informe o enunciado.")]
        [StringLength(SaveQuestion.StatementMax, ErrorMessage = "O enunciado deve ter até 500 caracteres.")]
        // Issue #218: o navegador conta a quebra como 1 (\n) e o envio manda \r\n; normaliza antes de validar.
        public string? Statement { get => field; set => field = value?.Replace("\r\n", "\n"); }

        [Required(ErrorMessage = "Informe a alternativa A.")]
        [StringLength(SaveQuestion.OptionMax, ErrorMessage = "A alternativa A deve ter até 300 caracteres.")]
        public string? OptionA { get; set; }

        [Required(ErrorMessage = "Informe a alternativa B.")]
        [StringLength(SaveQuestion.OptionMax, ErrorMessage = "A alternativa B deve ter até 300 caracteres.")]
        public string? OptionB { get; set; }

        [Required(ErrorMessage = "Informe a alternativa C.")]
        [StringLength(SaveQuestion.OptionMax, ErrorMessage = "A alternativa C deve ter até 300 caracteres.")]
        public string? OptionC { get; set; }

        [Required(ErrorMessage = "Informe a alternativa D.")]
        [StringLength(SaveQuestion.OptionMax, ErrorMessage = "A alternativa D deve ter até 300 caracteres.")]
        public string? OptionD { get; set; }

        [Required(ErrorMessage = "Marque a alternativa correta.")]
        [Range(0, 3, ErrorMessage = "Marque a alternativa correta.")]
        public int? Correct { get; set; }

        [Required(ErrorMessage = "Informe a explicação.")]
        [StringLength(SaveQuestion.ExplanationMax, ErrorMessage = "A explicação deve ter até 1000 caracteres.")]
        // Issue #218: o navegador conta a quebra como 1 (\n) e o envio manda \r\n; normaliza antes de validar.
        public string? Explanation { get => field; set => field = value?.Replace("\r\n", "\n"); }
    }
}

/// <summary>O que o "Sugerir" deixou na página: nada, formulário preenchido, pedido de confirmação ou falha.</summary>
public enum AiState
{
    None,
    Filled,
    Confirm,
    Failed,
}
