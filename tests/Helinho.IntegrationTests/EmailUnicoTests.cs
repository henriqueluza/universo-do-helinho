using Helinho.Application.Abstractions;
using Helinho.Application.Administradores;
using Helinho.Infrastructure.DependencyInjection;
using Helinho.Infrastructure.Fakes;
using Helinho.Infrastructure.Identidade;
using Helinho.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Helinho.IntegrationTests;

/// <summary>
/// #274 (ADR-0007 §4): o banco garante um e-mail normalizado por conta. Sem host web: só o contexto, o Identity e um banco
/// por teste. Contas sintéticas.
/// </summary>
[Collection(PostgresCollection.Name)]
public class EmailUnicoTests(PostgresFixture postgres)
{
    /// <summary>A mesma consulta do runbook (docs/operations/email-unico.md): contas com e-mail repetido.</summary>
    private const string ConsultaDuplicatas = """
        SELECT "NormalizedEmail", COUNT(*) AS contas, STRING_AGG("UserName", ', ' ORDER BY "UserName") AS usuarios
          FROM "AspNetUsers"
         WHERE "NormalizedEmail" IS NOT NULL
         GROUP BY "NormalizedEmail"
        HAVING COUNT(*) > 1
        """;

    private readonly string _connectionString =
        new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = $"email_{Guid.NewGuid():N}" }.ConnectionString;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private AppDbContext NewContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_connectionString).Options, new AnonymousCurrentUser());

    private static AppUser Conta(string? email) =>
        new() { Id = Guid.NewGuid(), UserName = $"u{Guid.NewGuid():N}"[..12], Email = email, NormalizedEmail = email?.ToUpperInvariant() };

    [Fact]
    public async Task Migracao_troca_EmailIndex_por_indice_unico_parcial()
    {
        await using var db = NewContext();
        await db.Database.MigrateAsync(Ct);

        Assert.False(db.Database.HasPendingModelChanges());
        var definicao = await db.Database.SqlQuery<string>($"""
            SELECT indexdef AS "Value" FROM pg_indexes WHERE tablename = 'AspNetUsers' AND indexname = 'EmailIndex'
            """).SingleAsync(Ct);
        Assert.Equal(
            "CREATE UNIQUE INDEX \"EmailIndex\" ON public.\"AspNetUsers\" USING btree (\"NormalizedEmail\") WHERE (\"NormalizedEmail\" IS NOT NULL)",
            definicao);
    }

    [Fact]
    public async Task Duas_contas_com_o_mesmo_e_mail_falham_no_banco_e_duas_sem_e_mail_continuam_aceitas()
    {
        await using var db = NewContext();
        await db.Database.MigrateAsync(Ct);

        db.Users.AddRange(Conta(null), Conta(null), Conta("unico@example.com"));
        await db.SaveChangesAsync(Ct);

        db.Users.Add(Conta("UNICO@example.com")); // só muda a caixa: mesmo NormalizedEmail
        var erro = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        var postgresErro = Assert.IsType<PostgresException>(erro.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, postgresErro.SqlState);
        Assert.Equal("EmailIndex", postgresErro.ConstraintName);
    }

    [Fact]
    public async Task Migracao_falha_com_e_mail_repetido_e_nao_apaga_nenhuma_conta()
    {
        await using var db = NewContext();
        var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
        await migrator.MigrateAsync("AddDailyQuestKind", Ct);
        db.Users.AddRange(Conta("repetido@example.com"), Conta("Repetido@Example.com"), Conta("outro@example.com"));
        await db.SaveChangesAsync(Ct);
        Assert.Equal(["REPETIDO@EXAMPLE.COM 2"], await DuplicatasAsync(db)); // a consulta do runbook acha o par

        var erro = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync(cancellationToken: Ct));

        Assert.Equal(PostgresErrorCodes.UniqueViolation, erro.SqlState);
        Assert.Equal(3, await db.Users.CountAsync(Ct));
        Assert.Contains(await db.Database.GetPendingMigrationsAsync(Ct), m => m.EndsWith("_AddUniqueEmailIndex", StringComparison.Ordinal));
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*)::int AS "Value" FROM pg_indexes WHERE tablename = 'AspNetUsers' AND indexname = 'EmailIndex'
            """).SingleAsync(Ct)); // a transação voltou: o índice antigo continua lá
    }

    [Fact]
    public async Task Cadastro_de_administrador_devolve_DuplicateEmail_quando_o_banco_recusa_o_e_mail()
    {
        await using (var db = NewContext())
        {
            await db.Database.MigrateAsync(Ct);
            db.Users.Add(Conta("gravado.por.script@example.com"));
            await db.SaveChangesAsync(Ct);
        }

        await using var provider = NovoProvedor();
        await using var scope = provider.CreateAsyncScope();
        var gateway = scope.ServiceProvider.GetRequiredService<AdminAccountGateway>();

        // Direto na porta, sem a checagem do caso de uso: é a corrida com um caminho que grava conta sem passar por ele.
        var erros = await gateway.CreateAdminAsync(new NewAdminAccount("adm-sintetico", "Gravado.Por.Script@example.com", Guid.NewGuid()), Ct);

        Assert.Equal(["DuplicateEmail"], erros);
    }

    private ServiceProvider NovoProvedor()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<ICurrentUser, AnonymousCurrentUser>();
        services.AddDbContext<AppDbContext>(o => o.UseNpgsql(_connectionString));
        services.AddIdentityCore<AppUser>().AddRoles<IdentityRole<Guid>>().AddAppIdentityStores();
        services.AddScoped<AdminAccountGateway>();
        return services.BuildServiceProvider();
    }

    private static async Task<List<string>> DuplicatasAsync(AppDbContext db)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = ConsultaDuplicatas;
        await db.Database.OpenConnectionAsync(Ct);
        try
        {
            var linhas = new List<string>();
            await using var reader = await command.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct))
            {
                linhas.Add($"{reader.GetString(0)} {reader.GetInt64(1)}");
            }

            return linhas;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }
}
