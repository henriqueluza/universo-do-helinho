using Helinho.Domain;
using Helinho.Infrastructure.Persistence;
using Helinho.Web.Composition;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Helinho.IntegrationTests;

/// <summary>Issue #222: comando <c>create-master</c>, que cria o primeiro master sem o seed. Um host por teste, banco próprio.</summary>
[Collection(PostgresCollection.Name)]
public class CreateMasterCommandTests(PostgresFixture postgres)
{
    private const string Email = "diretoria@helinho.example";
    private const string Password = "Fict1cia!Master";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IServiceProvider Host(HelinhoWebFactory root, LogCapturado logs, string seed = "false") =>
        root.WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.UseSetting("Seed:Enabled", seed);
            b.ConfigureLogging(l => l.AddProvider(logs));
        }).Services;

    /// <summary>Troca as variáveis no mesmo host (o comando as lê a cada execução) e roda o <c>create-master</c>.</summary>
    private static async Task<int?> CreateMasterAsync(IServiceProvider services, string email, string password, TextWriter error)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        configuration[CreateMasterCommand.EmailVariable] = email;
        configuration[CreateMasterCommand.PasswordVariable] = password;
        return await RunAsync(services, CreateMasterCommand.Name, error);
    }

    private static async Task<int?> RunAsync(IServiceProvider services, string command, TextWriter error) =>
        await SeedCommand.RunDatabaseCommandAsync(services, [command], error, Ct);

    private static async Task<IList<AppUser>> MastersAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().GetUsersInRoleAsync(RoleNames.Master);
    }

    private static async Task<bool> PasswordWorksAsync(IServiceProvider services, AppUser master, string password)
    {
        await using var scope = services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        return await users.CheckPasswordAsync((await users.FindByIdAsync(master.Id.ToString()))!, password);
    }

    [Fact]
    public async Task Com_banco_vazio_cria_o_master_uma_vez_e_nunca_registra_a_senha()
    {
        await using var root = new HelinhoWebFactory(postgres);
        var logs = new LogCapturado();
        using var output = new StringWriter();
        var services = Host(root, logs);
        Assert.Equal(0, await RunAsync(services, "migrate", output));

        Assert.Equal(1, await CreateMasterAsync(services, Email, "", output)); // falta variável
        Assert.Contains(CreateMasterCommand.PasswordVariable, output.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, await CreateMasterAsync(services, Email, "fraca", output)); // política do Identity
        Assert.Empty(await MastersAsync(services));

        Assert.Equal(0, await CreateMasterAsync(services, Email, Password, output));
        Assert.Equal(0, await CreateMasterAsync(services, Email, "Outr4!Senha", output)); // de novo, com outra senha

        var master = Assert.Single(await MastersAsync(services));
        Assert.Equal(Email, master.UserName);
        Assert.True(await PasswordWorksAsync(services, master, Password)); // a segunda execução não trocou a senha
        var everything = output + string.Join('\n', logs.Linhas);
        Assert.DoesNotContain(Password, everything, StringComparison.Ordinal);
        Assert.DoesNotContain("fraca", everything, StringComparison.Ordinal);
        Assert.DoesNotContain("Outr4!Senha", everything, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Com_master_ja_existente_nao_cria_outro()
    {
        await using var root = new HelinhoWebFactory(postgres);
        using var output = new StringWriter();
        var services = Host(root, new LogCapturado(), seed: "true");
        Assert.Equal(0, await RunAsync(services, "migrate", output)); // o seed cria o master sintético

        Assert.Equal(0, await CreateMasterAsync(services, Email, Password, output));

        Assert.Equal("master", Assert.Single(await MastersAsync(services)).UserName);
        Assert.Contains("Já existe um master", output.ToString(), StringComparison.Ordinal);
    }
}
