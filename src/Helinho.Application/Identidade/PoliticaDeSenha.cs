namespace Helinho.Application.Identidade;

/// <summary>
/// Política de senha de todas as contas (ADR-0007 §3, M13; ASVS 5.0 6.2.1 e 6.2.5): de 8 a 64 caracteres, sem regra
/// de composição. Vale na próxima definição de senha: a senha já gravada continua valendo no login.
/// </summary>
public static class PoliticaDeSenha
{
    public const int MinLength = 8;
    public const int MaxLength = 64;

    /// <summary>Código de erro do Identity para o máximo (o do mínimo é o do próprio Identity, <c>PasswordTooShort</c>).</summary>
    public const string TooLong = "PasswordTooLong";
}
