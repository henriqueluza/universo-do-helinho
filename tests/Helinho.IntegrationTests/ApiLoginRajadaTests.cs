using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Helinho.Application.Abstractions;
using Helinho.Application.Identidade;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Helinho.IntegrationTests;

/// <summary>
/// #482: rajada de login e banco sem conexão respondem 503 (P4, com Retry-After), nunca 500. Concorrência 1 e fila 0 tornam
/// a rajada determinística; a porta do Identity segura o primeiro login e simula o pool esgotado do Npgsql.
/// </summary>
[Collection(PostgresCollection.Name)]
public class ApiLoginRajadaTests(PostgresFixture postgres, ApiLoginRajadaTests.Host shared) : IClassFixture<ApiLoginRajadaTests.Host>
{
    private const string PoolEsgotado = "pool-esgotado";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static NpgsqlException PoolException() => new(
        "The connection pool has been exhausted, either raise 'Max Pool Size' (currently 1)", new TimeoutException());

    /// <summary>Um host para a classe (#215).</summary>
    public sealed class Host : IAsyncDisposable
    {
        private HelinhoWebFactory? _factory;

        public LogCapturado Logs { get; } = new();

        public PortaoDeLogin Portao { get; } = new();

        internal HelinhoWebFactory Get(PostgresFixture postgres) => _factory ??= new HelinhoWebFactory(postgres, configure: s => s
            .AddSingleton<ILoggerProvider>(Logs)
            .AddSingleton(new ApiAuthOptions { LoginConcurrencyLimit = 1, LoginQueueLimit = 0, LoginRateLimit = 1000 })
            .Replace(ServiceDescriptor.Scoped<ILoginIdentityGateway>(_ => Portao))
            .Replace(ServiceDescriptor.Singleton<IApiSessionValidator, ValidadorSemBanco>()));

        public ValueTask DisposeAsync() => _factory?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    public sealed class PortaoDeLogin : ILoginIdentityGateway
    {
        public TaskCompletionSource Entrou { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Libera { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<CredentialResult> VerifyAsync(string login, string password, CancellationToken cancellationToken)
        {
            if (login == PoolEsgotado)
            {
                throw PoolException();
            }

            Entrou.TrySetResult();
            await Libera.Task.WaitAsync(cancellationToken);
            return CredentialResult.Rejected;
        }

        public Task<Guid?> FindUserIdAsync(string login, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);
    }

    private sealed class ValidadorSemBanco : IApiSessionValidator
    {
        public Task<ValidatedSession?> ValidateAsync(string token, CancellationToken cancellationToken) => throw PoolException();
    }

    private Task<HttpResponseMessage> LoginAsync(string username) =>
        shared.Get(postgres).CreateClient().PostAsJsonAsync("/api/login", new { username, password = "Senha-Sintetica-1" }, Ct);

    private static async Task Assert503Async(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(5), response.Headers.RetryAfter?.Delta);
        var body = await response.Content.ReadAsStringAsync(Ct);
        using var json = JsonDocument.Parse(body);
        Assert.Equal("service_unavailable", json.RootElement.GetProperty("error").GetString());
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("message").GetString()));
        Assert.DoesNotContain("pool", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Npgsql", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Rajada_acima_do_limite_de_concorrencia_recebe_503_e_o_login_em_andamento_conclui()
    {
        var primeiro = LoginAsync("aluno-sintetico-1");
        await shared.Portao.Entrou.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        var rajada = await Task.WhenAll(Enumerable.Range(2, 20).Select(i => LoginAsync($"aluno-sintetico-{i}")));
        foreach (var response in rajada)
        {
            await Assert503Async(response);
        }

        shared.Portao.Libera.SetResult();
        Assert.Equal(HttpStatusCode.Unauthorized, (await primeiro).StatusCode);
    }

    [Theory]
    [InlineData("login")]
    [InlineData("profile")]
    public async Task Pool_esgotado_responde_503_sem_detalhe_do_driver_e_loga_a_classe_do_erro(string rota)
    {
        shared.Logs.Linhas.Clear();
        var client = shared.Get(postgres).CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "token-sintetico");
        var response = rota == "login" ? await LoginAsync(PoolEsgotado) : await client.GetAsync("/api/profile", Ct);

        await Assert503Async(response);
        Assert.Contains($"ErrorClass={nameof(NpgsqlException)}", shared.Logs.Linhas);
    }
}
