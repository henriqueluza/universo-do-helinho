using System.Security.Cryptography;
using System.Xml.Linq;
using Helinho.Application.Abstractions;
using Helinho.Infrastructure.DependencyInjection;
using Helinho.Infrastructure.Fakes;
using Helinho.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Helinho.IntegrationTests;

/// <summary>
/// Chaves do Data Protection cifradas em repouso com X.509 (ADR-0011 §5.6). Sem <c>WebApplicationFactory</c>: cada
/// "instância" é o contêiner de serviços que o <c>Program</c> monta com <c>AddDomainPersistence</c>, no mesmo banco.
/// </summary>
[Collection(PostgresCollection.Name)]
public class DataProtectionCertificateTests(PostgresFixture postgres)
{
    private const string Password = SyntheticCertificate.Password;
    private static readonly string CertA = SyntheticCertificate.Pfx("CN=helinho-teste-a");
    private static readonly string CertB = SyntheticCertificate.Pfx("CN=helinho-teste-b");

    private readonly string _connectionString =
        new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = $"t_{Guid.NewGuid():N}" }.ConnectionString;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IConfiguration Config(string? pfx = null, string? previous = null, string password = Password) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [DataProtectionCertificate.PfxKey] = pfx,
            [DataProtectionCertificate.PasswordKey] = password,
            [DataProtectionCertificate.PreviousPfxKey] = previous,
            [DataProtectionCertificate.PreviousPasswordKey] = Password,
        }).Build();

    /// <summary>Uma instância da aplicação: o mesmo registro do <c>Program</c>, com o ambiente pedido.</summary>
    private ServiceProvider Instance(IConfiguration config, string environment = "Development")
    {
        var services = new ServiceCollection();
        var connection = new Dictionary<string, string?> { ["ConnectionStrings:Default"] = _connectionString };
        var all = new ConfigurationBuilder().AddConfiguration(config).AddInMemoryCollection(connection).Build();
        services.AddSingleton<IHostEnvironment>(new FixedEnvironment(environment));
        services.AddLogging();
        services.AddScoped<ICurrentUser, AnonymousCurrentUser>();
        services.AddDomainPersistence(all);
        return services.BuildServiceProvider();
    }

    private async Task MigrateAsync()
    {
        await using var provider = Instance(Config());
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync(Ct);
    }

    private async Task<List<XElement>> StoredKeysAsync()
    {
        await using var provider = Instance(Config());
        await using var scope = provider.CreateAsyncScope();
        var xml = await scope.ServiceProvider.GetRequiredService<AppDbContext>().DataProtectionKeys.Select(k => k.Xml ?? "").ToListAsync(Ct);
        return xml.Select(XElement.Parse).ToList();
    }

    private static IDataProtector Protector(IServiceProvider services) =>
        services.GetRequiredService<IDataProtectionProvider>().CreateProtector("teste-sintetico");

    [Fact]
    public async Task Com_certificado_a_chave_gravada_sai_cifrada_e_outra_instancia_com_o_mesmo_certificado_le()
    {
        await MigrateAsync();
        await using var first = Instance(Config(CertA), "Production");
        first.GetRequiredService<IStartupValidator>().Validate();
        var payload = Protector(first).Protect("valor-sintetico");

        var key = Assert.Single(await StoredKeysAsync());
        Assert.Contains(key.Descendants(), e => e.Name.LocalName == "encryptedSecret");
        Assert.Empty(key.Descendants("masterKey").Descendants("value")); // o segredo não está em claro na linha

        await using var redeploy = Instance(Config(CertA), "Production");
        Assert.Equal("valor-sintetico", Protector(redeploy).Unprotect(payload));

        // Controle negativo: quem tem a cópia do banco e não o certificado não lê.
        await using var withoutCertificate = Instance(Config());
        Assert.ThrowsAny<CryptographicException>(() => Protector(withoutCertificate).Unprotect(payload));
    }

    [Fact]
    public async Task Chave_gravada_em_claro_antes_do_certificado_continua_legivel_e_a_rotacao_le_com_o_anterior()
    {
        await MigrateAsync();
        await using var plain = Instance(Config());
        var beforeCertificate = Protector(plain).Protect("antes-do-certificado");

        await using var withA = Instance(Config(CertA), "Production");
        Assert.Equal("antes-do-certificado", Protector(withA).Unprotect(beforeCertificate));

        // Chave nova cifrada com A (a em claro é revogada para forçar a criação).
        withA.GetRequiredService<Microsoft.AspNetCore.DataProtection.KeyManagement.IKeyManager>().RevokeAllKeys(DateTimeOffset.UtcNow);
        await using var withA2 = Instance(Config(CertA), "Production");
        var withCertificateA = Protector(withA2).Protect("cifrado-com-a");

        await using var rotated = Instance(Config(CertB, previous: CertA), "Production");
        Assert.Equal("cifrado-com-a", Protector(rotated).Unprotect(withCertificateA));

        await using var onlyB = Instance(Config(CertB), "Production");
        Assert.ThrowsAny<CryptographicException>(() => Protector(onlyB).Unprotect(withCertificateA));
    }

    [Theory]
    [InlineData("Production", false)]
    [InlineData("Staging", true)]
    [InlineData("Development", true)]
    public async Task Sem_certificado_a_subida_falha_so_em_Production(string environment, bool starts)
    {
        await using var provider = Instance(Config(), environment);
        var validator = provider.GetRequiredService<IStartupValidator>();

        if (starts)
        {
            validator.Validate();
            return;
        }

        var failure = Assert.Throws<OptionsValidationException>(validator.Validate);
        Assert.Contains(DataProtectionCertificate.PfxKey, Assert.Single(failure.Failures), StringComparison.Ordinal);
    }

    public static TheoryData<string, string?, string, string> Invalid() => new()
    {
        { "nao-e-base64!!", null, Password, DataProtectionCertificate.PfxKey },
        { CertA, null, "senha-errada", DataProtectionCertificate.PfxKey },
        { SyntheticCertificate.Pfx("CN=sem-chave-privada", withPrivateKey: false), null, Password, DataProtectionCertificate.PfxKey },
        { SyntheticCertificate.Pfx("CN=rsa-curta", keySize: 1024), null, Password, DataProtectionCertificate.PfxKey },
        { CertA, "nao-e-base64!!", Password, DataProtectionCertificate.PreviousPfxKey },
        { "", CertA, Password, DataProtectionCertificate.PreviousPfxKey },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void Certificado_invalido_derruba_a_subida_com_a_variavel_na_mensagem_e_sem_o_valor(string pfx, string? previous, string password, string variable)
    {
        var failure = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddDataProtection().ProtectKeysWithConfiguredCertificate(Config(pfx, previous, password)));

        Assert.Contains(variable, failure.Message, StringComparison.Ordinal);
        Assert.Null(failure.InnerException);
        foreach (var secret in new[] { pfx, previous ?? "", password }.Where(s => s.Length > 0))
        {
            Assert.DoesNotContain(secret, failure.Message, StringComparison.Ordinal);
        }
    }

    private sealed class FixedEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Helinho.Web";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
