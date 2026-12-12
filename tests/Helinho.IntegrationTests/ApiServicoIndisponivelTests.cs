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
/// #482: rajada de login e banco sem conexão respondem 503 (P4, Retry-After), nunca 500. Concorrência 1 e fila 0 tornam a
/// rajada determinística; o dublê segura o primeiro login e simula o pool esgotado do Npgsql. Um host para a classe (#215).
/// </summary>
[Collection(PostgresCollection.Name)]
public class ApiServicoIndisponivelTests(PostgresFixture postgres, ApiServicoIndisponivelTests.Host shared) : IClassFixture<ApiServicoIndisponivelTests.Host>
{
    private const string PoolEsgotado = "pool-esgotado";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public sealed class Host : IAsyncDisposable
    {
        private HelinhoWebFactory? _factory;

        public LogCapturado Logs { get; } = new();

        public Duble Duble { get; } = new();

        /// <summary>Banco criado antes do primeiro pedido: as chaves do Data Protection moram nele.</summary>
        internal async Task<HelinhoWebFactory> GetAsync(PostgresFixture postgres)
        {
            if (_factory is null)
            {
                var factory = new HelinhoWebFactory(postgres, configure: s => s
                    .AddSingleton<ILoggerProvider>(Logs)
                    .AddSingleton(new ApiAuthOptions { LoginConcurrencyLimit = 1, LoginQueueLimit = 0, LoginRateLimit = 1000 })
                    .Replace(ServiceDescriptor.Singleton<ILoginIdentityGateway>(Duble))
                    .Replace(ServiceDescriptor.Singleton<IApiSessionValidator>(Duble)));
                await factory.EnsureDatabaseAsync();
                _factory = factory;
            }

            return _factory;
        }

        public ValueTask DisposeAsync() => _factory?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    /// <summary>Fora do <see cref="Host"/>: a DI descartaria o host junto com um serviço que ela mesma criou.</summary>
    public sealed class Duble : ILoginIdentityGateway, IApiSessionValidator
    {
        public TaskCompletionSource Entrou { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Libera { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<CredentialResult> VerifyAsync(string login, string password, CancellationToken cancellationToken)
        {
            if (login == PoolEsgotado)
            {
                throw Pool();
            }

            Entrou.TrySetResult();
            await Libera.Task.WaitAsync(cancellationToken);
            return CredentialResult.Rejected;
        }

        public Task<Guid?> FindUserIdAsync(string login, CancellationToken cancellationToken) => Task.FromResult<Guid?>(null);

        public Task<ValidatedSession?> ValidateAsync(string token, CancellationToken cancellationToken) => throw Pool();

        private static NpgsqlException Pool() => new("The connection pool has been exhausted (Max Pool Size 1)", new TimeoutException());
    }

    private async Task<HttpResponseMessage> LoginAsync(string username) => await (await shared.GetAsync(postgres)).CreateClient()
        .PostAsJsonAsync("/api/login", new { username, password = "Senha-Sintetica-1" }, Ct);

    private static async Task Assert503Async(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(5), response.Headers.RetryAfter?.Delta);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.Equal("service_unavailable", JsonDocument.Parse(body).RootElement.GetProperty("error").GetString());
        Assert.DoesNotContain("pool", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Npgsql", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Rajada_acima_do_limite_de_concorrencia_recebe_503_e_o_login_em_andamento_conclui()
    {
        var primeiro = LoginAsync("aluno-sintetico-1");
        await shared.Duble.Entrou.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        foreach (var response in await Task.WhenAll(Enumerable.Range(2, 20).Select(i => LoginAsync($"aluno-sintetico-{i}"))))
        {
            await Assert503Async(response);
        }

        shared.Duble.Libera.SetResult();
        Assert.Equal(HttpStatusCode.Unauthorized, (await primeiro).StatusCode);
    }

    [Theory]
    [InlineData("login")]
    [InlineData("profile")]
    public async Task Pool_esgotado_responde_503_sem_detalhe_do_driver_e_loga_a_classe_do_erro(string rota)
    {
        shared.Logs.Linhas.Clear();
        var client = (await shared.GetAsync(postgres)).CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "token-sintetico");

        await Assert503Async(rota == "login" ? await LoginAsync(PoolEsgotado) : await client.GetAsync("/api/profile", Ct));
        Assert.Contains($"ErrorClass={nameof(NpgsqlException)}", shared.Logs.Linhas);
    }
}
