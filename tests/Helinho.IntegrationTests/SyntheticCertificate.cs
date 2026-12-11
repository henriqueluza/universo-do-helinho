using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Helinho.IntegrationTests;

/// <summary>Certificado autoassinado gerado na hora, em PFX base64, para as chaves do Data Protection (ADR-0011 §5.6).</summary>
public static class SyntheticCertificate
{
    public const string Password = "senha-sintetica-do-pfx";

    /// <summary>Um só por execução: a <see cref="HelinhoWebFactory"/> o entrega a todo host, que em Production exige certificado.</summary>
    public static readonly string Default = Pfx("CN=helinho-teste");

    public static string Pfx(string subject, int keySize = 2048, bool withPrivateKey = true)
    {
        using var rsa = RSA.Create(keySize);
        var request = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        using var publicOnly = X509CertificateLoader.LoadCertificate(certificate.RawData);
        return Convert.ToBase64String((withPrivateKey ? certificate : publicOnly).Export(X509ContentType.Pfx, Password));
    }
}
