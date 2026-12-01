using Helinho.Domain;
using Helinho.Infrastructure.Identidade;

namespace Helinho.Web.Composition;

/// <summary>
/// <c>create-master</c> (Issue #222): cria o primeiro master a partir de variáveis de ambiente, sem o seed sintético.
/// A senha nunca é escrita na saída nem no log; o login do master é o próprio e-mail.
/// </summary>
public static class CreateMasterCommand
{
    public const string Name = "create-master";
    public const string EmailVariable = "HELINHO_MASTER_EMAIL";
    public const string PasswordVariable = "HELINHO_MASTER_PASSWORD";

    public static async Task<int> RunAsync(IServiceProvider services, TextWriter error, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var email = configuration[EmailVariable]?.Trim();
        var password = configuration[PasswordVariable];
        if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(password))
        {
            await error.WriteLineAsync($"ERRO: defina {EmailVariable} e {PasswordVariable} para criar o primeiro master; nada foi gravado.");
            return 1;
        }

        if (!EmailAddress.IsValid(email))
        {
            await error.WriteLineAsync($"ERRO: {EmailVariable} não é um e-mail válido; nada foi gravado.");
            return 1;
        }

        var errors = await scope.ServiceProvider.GetRequiredService<FirstMasterAccount>().CreateAsync(email, password, cancellationToken);
        if (errors is null)
        {
            await error.WriteLineAsync("Já existe um master; nada foi gravado e nenhuma senha foi trocada.");
            return 0;
        }

        if (errors.Count > 0)
        {
            await error.WriteLineAsync(
                $"ERRO: o Identity recusou a conta ({string.Join(", ", errors)}). A senha precisa de 6 ou mais caracteres, "
                + "com minúscula, maiúscula, dígito e símbolo; nada foi gravado.");
            return 1;
        }

        await error.WriteLineAsync("Primeiro master criado. Apague as variáveis do ambiente.");
        return 0;
    }
}
