using Helinho.Application.Abstractions;
using Helinho.Infrastructure.DependencyInjection;
using Helinho.Infrastructure.Seeding;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Helinho.IntegrationTests;

/// <summary>WebApplicationFactory apontando para o PostgreSQL do container.</summary>
public sealed class HelinhoWebFactory(PostgresFixture postgres, string? seedPassword = null, IClock? clock = null, bool realCookieAuth = false,
    Action<IServiceCollection>? configure = null, string? studentSeedPassword = null) : WebApplicationFactory<Program>
{
    // Banco próprio por fábrica (o migrate o cria): o seed de conteúdo não vaza questões para testes que contam as suas.
    private readonly string _connectionString =
        new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = $"t_{Guid.NewGuid():N}" }.ConnectionString;

    public string ConnectionString => _connectionString;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Default", _connectionString);
        // Sem senha explícita, usa uma aleatória por fábrica (o seed exige a variável); "" simula a ausência.
        builder.UseSetting("HELINHO_SEED_PASSWORD", seedPassword ?? $"{Guid.NewGuid():N}Aa1!");
        // Senha própria dos alunos do seed (Issue #115); "" simula a ausência, mesmo com a variável no ambiente da máquina.
        builder.UseSetting(PeopleSeeder.StudentPasswordVariable, studentSeedPassword ?? "");
        // ADR-0003 §6.4: o trabalhador da fila fica desligado nos testes; quem precisa chama IJobProcessor direto.
        builder.UseSetting("Fila:Worker:Enabled", "false");
        // ADR-0011 §5.6: em Production a subida exige o certificado das chaves do Data Protection; aqui, um sintético.
        builder.UseSetting(DataProtectionCertificate.PfxKey, SyntheticCertificate.Default);
        builder.UseSetting(DataProtectionCertificate.PasswordKey, SyntheticCertificate.Password);

        builder.ConfigureServices(services =>
        {
            if (clock is not null)
            {
                services.AddSingleton(clock); // substitui o IClock registrado (último vence)
            }

            // Esquema de teste só autentica; desafio e acesso negado continuam no cookie real do painel.
            if (!realCookieAuth)
            {
                services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, null);
                services.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = TestAuthHandler.SchemeName);
            }

            configure?.Invoke(services);
        });
    }

    /// <summary>Cria o esquema do banco (e o seed sintético) antes de renderizar páginas que consultam dados.</summary>
    public async Task EnsureDatabaseAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DatabaseSeeder>().RunAsync(CancellationToken.None);
    }
}
