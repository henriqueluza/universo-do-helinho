using System.Collections.Frozen;
using Helinho.Application.Identidade;
using Helinho.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Infrastructure.Identidade;

/// <summary>
/// A parte da <see cref="PoliticaDeSenha"/> que o Identity não tem: máximo de 64, lista de senhas comuns e senha igual
/// ao usuário, à matrícula ou ao e-mail da conta. O mínimo de 8 e o fim da composição ficam nas opções do Identity. Só
/// roda quando uma senha é definida (criação e link do e-mail); o login não passa por aqui.
/// </summary>
public sealed class PoliticaDeSenhaValidator(AppDbContext db) : IPasswordValidator<AppUser>
{
    private static readonly Lazy<FrozenSet<string>> Comuns = new(CarregarComuns);

    public async Task<IdentityResult> ValidateAsync(UserManager<AppUser> manager, AppUser user, string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            return IdentityResult.Success; // senha vazia: o validador padrão do Identity já recusa pelo mínimo
        }

        // A busca é só pela ficha da própria conta (UserId).
        // ignora-filtro: a senha do aluno é definida pelo link do e-mail, sem usuário de painel nem unidade de contexto.
        var aluno = await db.Students.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.UserId == user.Id)
            .Select(s => new { s.Enrollment, s.GuardianEmail })
            .FirstOrDefaultAsync();
        var recusas = Recusas(password, [user.UserName, user.Email, aluno?.Enrollment, aluno?.GuardianEmail]);
        return recusas.Count == 0
            ? IdentityResult.Success
            : IdentityResult.Failed([.. recusas.Select(code => new IdentityError { Code = code, Description = code })]);
    }

    /// <summary>
    /// Códigos de recusa da senha, fora o mínimo. A comparação com a lista de senhas comuns e com os dados da conta não
    /// diferencia maiúsculas e ignora os espaços das pontas.
    /// </summary>
    public static IReadOnlyList<string> Recusas(string password, IEnumerable<string?> dadosDaConta)
    {
        var recusas = new List<string>();
        if (password.Length > PoliticaDeSenha.MaxLength)
        {
            recusas.Add(PoliticaDeSenha.TooLong);
        }

        var senha = password.Trim();
        if (Comuns.Value.Contains(senha))
        {
            recusas.Add(PoliticaDeSenha.TooCommon);
        }

        if (dadosDaConta.Any(d => !string.IsNullOrWhiteSpace(d) && string.Equals(d.Trim(), senha, StringComparison.OrdinalIgnoreCase)))
        {
            recusas.Add(PoliticaDeSenha.SameAsAccount);
        }

        return recusas;
    }

    /// <summary>Se a senha cabe na política, sem passar pelo Identity (seed).</summary>
    public static bool DentroDaPolitica(string password) =>
        password.Length is >= PoliticaDeSenha.MinLength and <= PoliticaDeSenha.MaxLength && !Comuns.Value.Contains(password.Trim());

    /// <summary>
    /// Lista embutida (SecLists, MIT; fonte no cabeçalho do recurso). Linha com # é comentário; nas outras, senhas
    /// separadas por espaço. Carregada uma vez, sem diferenciar maiúsculas.
    /// </summary>
    private static FrozenSet<string> CarregarComuns()
    {
        using var stream = typeof(PoliticaDeSenhaValidator).Assembly.GetManifestResourceStream("senhas-comuns.txt")
            ?? throw new InvalidOperationException("Recurso senhas-comuns.txt não embutido no assembly.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd()
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(linha => !linha.StartsWith('#'))
            .SelectMany(linha => linha.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }
}
