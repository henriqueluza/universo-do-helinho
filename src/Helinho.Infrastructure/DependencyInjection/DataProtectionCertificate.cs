using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Helinho.Infrastructure.DependencyInjection;

/// <summary>
/// ADR-0011 §5.6 (H11): as chaves do Data Protection gravadas em <c>DataProtectionKeys</c> saem cifradas com um certificado
/// X.509 (PFX em base64 e senha, por variável de ambiente sensível). Uma cópia do banco sem o certificado não forja cookie
/// de sessão nem link de troca de senha. Obrigatório em <c>Production</c>; fora dela, sem certificado, as chaves ficam em claro.
/// Chaves já gravadas em claro continuam legíveis; as gravadas com o certificado anterior, só com ele em <c>Previous*</c>.
/// </summary>
public static class DataProtectionCertificate
{
    public const string PfxKey = "DataProtection:CertificatePfxBase64";
    public const string PasswordKey = "DataProtection:CertificatePassword";
    public const string PreviousPfxKey = "DataProtection:PreviousCertificatePfxBase64";
    public const string PreviousPasswordKey = "DataProtection:PreviousCertificatePassword";
    public const int MinRsaKeySize = 2048;

    /// <summary>Lido no registro: a API do framework recebe o certificado pronto. Erro derruba a subida; a mensagem cita a variável, nunca o valor.</summary>
    public static IDataProtectionBuilder ProtectKeysWithConfiguredCertificate(this IDataProtectionBuilder builder, IConfiguration configuration)
    {
        var current = Load(configuration, PfxKey, PasswordKey);
        var previous = Load(configuration, PreviousPfxKey, PreviousPasswordKey);
        if (current is null && previous is not null)
        {
            throw new InvalidOperationException($"{PreviousPfxKey} só vale junto com {PfxKey}: o anterior só decifra, quem cifra as chaves novas é o atual.");
        }

        if (current is not null)
        {
            builder.ProtectKeysWithCertificate(current); // cifra as chaves novas e também decifra as cifradas com ele
        }

        if (previous is not null)
        {
            builder.UnprotectKeysWithAnyCertificate(previous); // rotação: só decifra as chaves gravadas antes da troca
        }

        var configured = current is not null;
        builder.Services.AddOptions<DataProtectionCertificateOptions>()
            .Configure(o => o.Configured = configured)
            .Validate<IHostEnvironment>(
                (o, environment) => o.Configured || !environment.IsProduction(),
                $"Em Production, {PfxKey} e {PasswordKey} são obrigatórias: sem elas as chaves do Data Protection ficariam em claro no banco (ADR-0011 §5.6).")
            .ValidateOnStart();
        return builder;
    }

    private static X509Certificate2? Load(IConfiguration configuration, string pfxKey, string passwordKey)
    {
        var base64 = configuration[pfxKey];
        if (string.IsNullOrWhiteSpace(base64))
        {
            return null; // variável vazia vale como ausente
        }

        byte[] pfx;
        try
        {
            pfx = Convert.FromBase64String(base64.Trim());
        }
        catch (FormatException)
        {
            throw new InvalidOperationException($"{pfxKey} não é base64 válido. Gere com: base64 < certificado.pfx | tr -d '\\n'.");
        }

        X509Certificate2 certificate;
        try
        {
            // macOS não aceita EphemeralKeySet; no contêiner Linux a chave privada fica só na memória.
            var flags = OperatingSystem.IsMacOS() ? X509KeyStorageFlags.DefaultKeySet : X509KeyStorageFlags.EphemeralKeySet;
            certificate = X509CertificateLoader.LoadPkcs12(pfx, configuration[passwordKey], flags, Pkcs12LoaderLimits.Defaults);
        }
        catch (CryptographicException)
        {
            // Sem a exceção interna: a mensagem do framework não é nossa para garantir que não traga o conteúdo.
            throw new InvalidOperationException($"{pfxKey} não abre como PFX com a senha de {passwordKey}: senha incorreta ou arquivo que não é PFX.");
        }

        using var rsa = certificate.GetRSAPublicKey();
        if (!certificate.HasPrivateKey || rsa is null || rsa.KeySize < MinRsaKeySize)
        {
            certificate.Dispose();
            throw new InvalidOperationException($"{pfxKey} precisa de certificado RSA de {MinRsaKeySize} bits ou mais, com a chave privada no PFX.");
        }

        return certificate;
    }
}

/// <summary>Só o fato, para o <c>ValidateOnStart</c>: o certificado e a senha nunca entram em opções nem em log.</summary>
public sealed class DataProtectionCertificateOptions
{
    public bool Configured { get; set; }
}
