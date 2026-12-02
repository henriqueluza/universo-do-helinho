using Helinho.Infrastructure.Persistence;
using Helinho.Web.Composition;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Helinho.IntegrationTests;

/// <summary>Issue #95: comandos <c>migrate</c> e <c>seed</c> e a flag <c>Seed:Enabled</c>. Cada teste usa um banco próprio e vazio.</summary>
[Collection(PostgresCollection.Name)]
public class DatabaseCommandTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Host no ambiente dado; sem <paramref name="seedEnabled"/>, vale o padrão da configuração daquele ambiente.</summary>
    private static IServiceProvider Host(HelinhoWebFactory root, string environment, string? seedEnabled = null) =>
        root.WithWebHostBuilder(b =>
        {
            b.UseEnvironment(environment);
            if (seedEnabled is not null)
            {
                b.UseSetting("Seed:Enabled", seedEnabled);
            }
        }).Services;

    private static Task<int?> RunAsync(IServiceProvider services, string command, TextWriter? error = null) =>
        SeedCommand.RunDatabaseCommandAsync(services, [command], error ?? TextWriter.Null, Ct);

    /// <summary>Registros que o seed cria: usuários, unidades, questões e sessões de quiz (ignora-filtro: o teste não tem unidade de contexto).</summary>
    private static async Task<int[]> CountSeedRowsAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(Ct));
        return
        [
            await db.Users.IgnoreQueryFilters().CountAsync(Ct), await db.Units.IgnoreQueryFilters().CountAsync(Ct),
            await db.Questions.IgnoreQueryFilters().CountAsync(Ct), await db.QuizSessions.IgnoreQueryFilters().CountAsync(Ct),
        ];
    }

    /// <summary>Issue #228/#336: o Program.cs sai antes de <c>app.RunAsync()</c> quando o comando é de banco, então o trabalhador da fila não sobe.</summary>
    [Theory]
    [InlineData("migrate")]
    [InlineData("seed")]
    public async Task Comando_de_banco_devolve_codigo_de_saida_e_por_isso_o_host_nao_chega_a_rodar_o_trabalhador(string command)
    {
        await using var root = new HelinhoWebFactory(postgres);
        var services = Host(root, "Production");

        Assert.NotNull(await RunAsync(services, command)); // não nulo: TryRunSeedCommandAsync devolve true e o Program faz return
        Assert.Null(await RunAsync(services, "serve")); // sem comando: segue para app.RunAsync()
    }

    [Fact]
    public async Task Migrate_com_a_flag_desligada_por_padrao_aplica_as_migracoes_e_nao_semeia()
    {
        await using var root = new HelinhoWebFactory(postgres);
        var services = Host(root, "Production"); // sem Seed:Enabled: o padrão é desligado

        Assert.Equal(0, await RunAsync(services, "migrate"));

        Assert.All(await CountSeedRowsAsync(services), count => Assert.Equal(0, count));
    }

    [Fact]
    public async Task Migrate_em_producao_sem_seed_cria_as_seis_conquistas_e_e_idempotente_sem_apagar_nada()
    {
        await using var root = new HelinhoWebFactory(postgres);
        var services = Host(root, "Production", seedEnabled: "false");
        Assert.Equal(0, await RunAsync(services, "migrate"));
        Guid strayId;
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(Helinho.Domain.BadgeCatalog.All.Select(b => b.Code).Order(), await db.Badges.Select(b => b.Code).OrderBy(c => c).ToListAsync(Ct));
            var stray = new Helinho.Domain.Entities.Badge("selo-manual", "Selo manual", "x"); // selo fora do catálogo: produção não apaga
            db.Badges.Add(stray);
            await db.SaveChangesAsync(Ct);
            strayId = stray.Id;
        }

        Assert.Equal(0, await RunAsync(services, "migrate")); // segunda execução

        await using var check = services.CreateAsyncScope();
        var badges = await check.ServiceProvider.GetRequiredService<AppDbContext>().Badges.ToListAsync(Ct);
        Assert.Equal(Helinho.Domain.BadgeCatalog.All.Count + 1, badges.Count);
        Assert.Contains(badges, b => b.Id == strayId);
    }

    [Fact]
    public async Task Migrate_com_a_flag_ligada_semeia_e_e_idempotente()
    {
        await using var root = new HelinhoWebFactory(postgres);
        var services = Host(root, "Production", seedEnabled: "true");

        Assert.Equal(0, await RunAsync(services, "migrate"));
        var first = await CountSeedRowsAsync(services);
        Assert.Equal(0, await RunAsync(services, "migrate")); // segunda execução: não falha nem duplica

        Assert.All(first, count => Assert.True(count > 0));
        Assert.Equal(first, await CountSeedRowsAsync(services));
    }

    [Fact]
    public async Task Seed_com_a_flag_desligada_nao_grava_nada_e_sinaliza_erro()
    {
        await using var root = new HelinhoWebFactory(postgres);
        var services = Host(root, "Production", seedEnabled: "false");
        Assert.Equal(0, await RunAsync(services, "migrate")); // cria o esquema, para poder contar os registros
        using var error = new StringWriter();

        var exitCode = await RunAsync(services, "seed", error);

        Assert.NotEqual(0, exitCode);
        Assert.Contains("Seed__Enabled", error.ToString(), StringComparison.Ordinal);
        Assert.All(await CountSeedRowsAsync(services), count => Assert.Equal(0, count));
    }

    [Fact]
    public async Task Seed_em_Development_continua_migrando_e_semeando()
    {
        await using var root = new HelinhoWebFactory(postgres);
        var services = Host(root, "Development"); // appsettings.Development.json liga a flag: o fluxo local não muda

        Assert.Equal(0, await RunAsync(services, "seed"));

        Assert.All(await CountSeedRowsAsync(services), count => Assert.True(count > 0));
        Assert.Null(await RunAsync(services, "outro")); // sem comando de banco, o host segue a subida normal
    }
}
