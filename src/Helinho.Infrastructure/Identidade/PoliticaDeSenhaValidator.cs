using Helinho.Application.Identidade;
using Helinho.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;

namespace Helinho.Infrastructure.Identidade;

/// <summary>
/// A parte da <see cref="PoliticaDeSenha"/> que o Identity não tem: o máximo de 64. O mínimo de 8 e o fim da composição
/// ficam nas opções do Identity. Só roda quando uma senha é definida (criação e link do e-mail); o login não passa por aqui.
/// </summary>
public sealed class PoliticaDeSenhaValidator : IPasswordValidator<AppUser>
{
    public Task<IdentityResult> ValidateAsync(UserManager<AppUser> manager, AppUser user, string? password) =>
        Task.FromResult(password is { Length: > PoliticaDeSenha.MaxLength }
            ? IdentityResult.Failed(new IdentityError { Code = PoliticaDeSenha.TooLong, Description = PoliticaDeSenha.TooLong })
            : IdentityResult.Success);

    /// <summary>Se a senha cabe na política, sem passar pelo Identity (seed).</summary>
    public static bool DentroDaPolitica(string password) =>
        password.Length is >= PoliticaDeSenha.MinLength and <= PoliticaDeSenha.MaxLength;
}
