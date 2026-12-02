namespace Helinho.Application.Identidade;

/// <summary>
/// Política de senha de todas as contas (ADR-0007 §3, M13; ASVS 5.0 6.2.1, 6.2.4 e 6.2.5): de 8 a 64 caracteres, sem
/// regra de composição. Senha comum ou igual ao usuário, à matrícula ou ao e-mail da conta é recusada. Vale na próxima
/// definição de senha: a senha já gravada continua valendo no login.
/// </summary>
public static class PoliticaDeSenha
{
    public const int MinLength = 8;
    public const int MaxLength = 64;

    /// <summary>Códigos de erro do Identity próprios da política (os do mínimo e da composição são os do Identity).</summary>
    public const string TooLong = "PasswordTooLong";
    public const string TooCommon = "PasswordTooCommon";
    public const string SameAsAccount = "PasswordSameAsAccount";
}
