using Helinho.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Helinho.Infrastructure.DependencyInjection;

public static class DomainPersistenceExtensions
{
    /// <summary>Nome fixo: isola as chaves desta aplicação e não varia com o caminho do contêiner. Trocar invalida cookies e tokens já emitidos.</summary>
    public const string DataProtectionApplicationName = "universo-do-helinho";

    private const string GssEncryptionModeKeyword = "GSS Encryption Mode";
    private const string MaxPoolSizeKeyword = "Maximum Pool Size";
    private const string NoResetOnCloseKeyword = "No Reset On Close";

    /// <summary>
    /// Conexões por réplica do web (Issue #483). O padrão do Npgsql (100) ocupa o <c>max_connections</c> inteiro do
    /// PostgreSQL (100): 2 réplicas × 40 = 80 deixam 20 para o <c>psql</c> e o <c>pg_dump</c> do runbook e o painel da
    /// Railway, que entram com o mesmo usuário (superusuário) e não contam com a reserva do servidor. Conta em ADR-0011 §6.
    /// </summary>
    public const int MaxPoolSizePerReplica = 40;

    /// <summary>
    /// Desliga a negociação de criptografia GSS (Kerberos, que este sistema não usa) quando a connection string não a pede.
    /// Com o padrão do Npgsql (<c>Prefer</c>), toda abertura que falha é repetida com o tempo que sobrou; na abertura
    /// síncrona (a do anel de chaves do Data Protection), sobrando menos de 1 ms o Npgsql 10.0.3 grava tempo limite 0
    /// no soquete, que significa "sem limite": com um servidor que aceita o TCP e não responde, a thread nunca volta.
    /// </summary>
    public static string? WithoutGssNegotiation(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return connectionString;
        }

        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        if (!Declares(builder, GssEncryptionModeKeyword))
        {
            builder.GssEncryptionMode = GssEncryptionMode.Disable;
        }

        return builder.ConnectionString;
    }

    /// <summary>
    /// Pool com folga para administração e réplicas (<see cref="MaxPoolSizePerReplica"/>) e sem o <c>DISCARD ALL</c> a cada
    /// devolução de conexão (<c>No Reset On Close</c>), salvo valor explícito na connection string. Seguro porque nenhum
    /// código deixa estado de sessão na conexão: só há trava <c>pg_advisory_xact_lock</c> e <c>LOCK TABLE</c> (das migrações
    /// do EF Core), que terminam com a transação, e o Npgsql desfaz na devolução a transação que ficou aberta.
    /// <c>SET</c> de sessão, <c>LISTEN</c>, tabela temporária ou trava de sessão vazariam para a próxima requisição.
    /// </summary>
    public static string? WithPoolDefaults(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return connectionString;
        }

        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        if (!Declares(builder, MaxPoolSizeKeyword))
        {
            builder.MaxPoolSize = MaxPoolSizePerReplica;
        }

        if (!Declares(builder, NoResetOnCloseKeyword))
        {
            builder.NoResetOnClose = true;
        }

        return builder.ConnectionString;
    }

    // Keys traz só o que a connection string declarou, pelo nome canônico (ContainsKey responde true para toda palavra-chave válida).
    private static bool Declares(NpgsqlConnectionStringBuilder builder, string canonicalKeyword) =>
        builder.Keys.Any(key => string.Equals(key, canonicalKeyword, StringComparison.OrdinalIgnoreCase));

    /// <summary>Slice 1b: persistência. A connection string vem de ConnectionStrings__Default (variável de ambiente).</summary>
    public static IServiceCollection AddDomainPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(WithPoolDefaults(WithoutGssNegotiation(configuration.GetConnectionString("Default")))));
        services.AddScoped<Helinho.Application.Abstractions.IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());
        services.AddScoped<Helinho.Application.Abstractions.IJobQueue, JobQueue>();
        // Trabalhador da fila (ADR-0003 §6): o processador abre um escopo por item, por isso é singleton.
        services.AddSingleton<Helinho.Application.Abstractions.IJobProcessor, JobProcessor>();
        services.TryAddSingleton(TimeProvider.System);

        // ADR-0002 §9: chaves na tabela DataProtectionKeys, para o cookie do painel sobreviver a um redeploy.
        services.AddDataProtection()
            .SetApplicationName(DataProtectionApplicationName)
            .PersistKeysToDbContext<AppDbContext>()
            .ProtectKeysWithConfiguredCertificate(configuration); // ADR-0011 §5.6: cifradas em repouso
        // O repositório do pacote escreve o XML da chave em log no nível Debug: a categoria nunca desce de Information.
        services.AddLogging(logging => logging.AddFilter("Microsoft.AspNetCore.DataProtection.EntityFrameworkCore", LogLevel.Information));
        return services;
    }
}
