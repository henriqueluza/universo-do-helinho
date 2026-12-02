using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Helinho.Web.Pages.Conta;

/// <summary>
/// Destino da re-execução de status (<c>?c=&lt;status&gt;</c>). Só o 429 mostra a página: qualquer outro status
/// (400 do antiforgery, 403, 404) mantém o corpo vazio de antes, para a tela não mentir sobre a causa.
/// </summary>
public sealed class LimiteExcedidoModel : PageModel
{
    public IActionResult OnGet(int? c) =>
        c is null || c == StatusCodes.Status429TooManyRequests ? Page() : new EmptyResult();
}
