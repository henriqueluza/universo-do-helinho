using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Google.Apis.Http;
using Helinho.Application.Abstractions;
using Helinho.Infrastructure.Push;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Helinho.UnitTests;

/// <summary>
/// Issue #453: o adaptador do FCM contra um <see cref="HttpMessageHandler"/> falso via <c>AppOptions.HttpClientFactory</c>,
/// uma linha da tabela do ADR-0010 §4.2 por caso. Nada sai para a rede: o mesmo handler responde o token OAuth e o FCM.
/// </summary>
public class FcmPushSenderTests
{
    private const string DeviceToken = "token-de-aparelho-sintetico";
    private const string AccessToken = "token-oauth-sintetico";
    private const string ProviderEcho = "eco-do-fcm";
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 15, 0, 0, TimeSpan.Zero);

    /// <summary>Conta de serviço sintética com uma chave RSA gerada na hora: nada de chave no repositório.</summary>
    public static readonly string ServiceAccountJson = JsonSerializer.Serialize(new Dictionary<string, string>
    {
        ["type"] = "service_account",
        ["project_id"] = "projeto-sintetico",
        ["private_key_id"] = "id-sintetico",
        ["private_key"] = RSA.Create(2048).ExportPkcs8PrivateKeyPem(),
        ["client_email"] = "envio@projeto-sintetico.iam.gserviceaccount.com",
        ["client_id"] = "1",
        ["token_uri"] = "https://oauth2.googleapis.com/token",
    });

    private static readonly PushMessage Message = new(
        DeviceToken, "ios", "titulo-sintetico", "corpo-sintetico",
        new Dictionary<string, string> { ["type"] = "event_new", ["screen"] = "home", ["ref"] = "evento-1", ["aluno"] = "nao-vai" },
        "event_new", Now.AddHours(2));

    private sealed class StubFactory(Func<HttpResponseMessage> fcm, HttpStatusCode tokenStatus) : HttpClientFactory
    {
        public List<(HttpRequestMessage Request, string Body)> FcmRequests { get; } = [];
        private Func<HttpResponseMessage> Fcm => fcm;
        private HttpStatusCode TokenStatus => tokenStatus;

        protected override HttpMessageHandler CreateHandler(CreateHttpClientArgs args)
        {
            // Sem a repetição embutida do SDK (até 4 vezes, com espera), que só atrasaria os casos de 503 e rede.
            args.Initializers.Add(new NoRetry());
            return new Stub(this);
        }

        private sealed class NoRetry : IConfigurableHttpClientInitializer
        {
            public void Initialize(ConfigurableHttpClient httpClient) => httpClient.MessageHandler.NumTries = 1;
        }

        private sealed class Stub(StubFactory owner) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (request.RequestUri!.Host == "oauth2.googleapis.com")
                {
                    return new HttpResponseMessage(owner.TokenStatus)
                    {
                        Content = new StringContent(owner.TokenStatus == HttpStatusCode.OK
                            ? $$"""{"access_token":"{{AccessToken}}","expires_in":3600,"token_type":"Bearer"}"""
                            : $$"""{"error":"invalid_grant","error_description":"{{ProviderEcho}}"}"""),
                    };
                }

                owner.FcmRequests.Add((request, await request.Content!.ReadAsStringAsync(cancellationToken)));
                return owner.Fcm();
            }
        }
    }

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class CapturingLogger : ILogger<FcmPushSender>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add($"{logLevel} {formatter(state, exception)} {exception}");
    }

    private static async Task<(PushSendResult Result, StubFactory Factory)> SendAsync(
        Func<HttpResponseMessage> fcm, HttpStatusCode tokenStatus = HttpStatusCode.OK)
    {
        var factory = new StubFactory(fcm, tokenStatus);
        var logs = new CapturingLogger();
        var options = Options.Create(new PushOptions { Provider = "Fcm", ProjectId = "projeto-sintetico", ServiceAccountJson = ServiceAccountJson });
        using var sender = new FcmPushSender(options, new FixedTime(), logs, factory);

        var result = await sender.SendAsync(Message, TestContext.Current.CancellationToken);

        // Nada de token, texto, credencial nem mensagem do FCM em log ou no resultado.
        string[] secrets = [DeviceToken, AccessToken, "titulo-sintetico", "corpo-sintetico", ProviderEcho, "PRIVATE KEY"];
        Assert.All(secrets, secret => Assert.DoesNotContain(secret, string.Join('\n', logs.Lines) + result, StringComparison.Ordinal));
        return (result, factory);
    }

    private static Func<HttpResponseMessage> Error(int status, string grpc, string? fcmCode = null, string? field = null, string? retryAfter = null) => () =>
    {
        var details = new List<object>();
        if (fcmCode is not null) details.Add(new Dictionary<string, object> { ["@type"] = "type.googleapis.com/google.firebase.fcm.v1.FcmError", ["errorCode"] = fcmCode });
        if (field is not null) details.Add(new Dictionary<string, object> { ["@type"] = "type.googleapis.com/google.rpc.BadRequest", ["fieldViolations"] = new[] { new { field, description = ProviderEcho } } });
        var body = JsonSerializer.Serialize(new { error = new { code = status, message = $"{ProviderEcho} {DeviceToken}", status = grpc, details } });
        var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) };
        if (retryAfter is not null) response.Headers.Add("Retry-After", retryAfter);
        return response;
    };

    [Fact]
    public async Task Status_200_devolve_Sent_com_o_nome_e_o_corpo_leva_android_apns_e_os_quatro_campos_da_P24()
    {
        var (result, factory) = await SendAsync(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"name":"projects/projeto-sintetico/messages/0:1"}"""),
        });

        Assert.Equal(new PushSendResult.Sent("projects/projeto-sintetico/messages/0:1"), result);
        var (request, body) = Assert.Single(factory.FcmRequests);
        Assert.Equal("https://fcm.googleapis.com/v1/projects/projeto-sintetico/messages:send", request.RequestUri!.ToString());
        Assert.Equal($"Bearer {AccessToken}", request.Headers.Authorization!.ToString());
        var message = JsonDocument.Parse(body).RootElement.GetProperty("message");
        Assert.Equal(DeviceToken, message.GetProperty("token").GetString());
        Assert.Equal("""{"title":"titulo-sintetico","body":"corpo-sintetico"}""", message.GetProperty("notification").GetRawText());
        Assert.Equal("""{"type":"event_new","screen":"home","quiz_type":"","ref":"evento-1"}""", message.GetProperty("data").GetRawText());
        Assert.Equal("""{"collapse_key":"event_new","ttl":"7200s"}""", message.GetProperty("android").GetRawText());
        var headers = message.GetProperty("apns").GetProperty("headers");
        Assert.Equal("event_new", headers.GetProperty("apns-collapse-id").GetString());
        Assert.Equal(Now.AddHours(2).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), headers.GetProperty("apns-expiration").GetString());
        Assert.IsType<Google.Apis.Logging.NullLogger>(Google.ApplicationContext.Logger);
    }

    [Theory]
    [InlineData(404, "NOT_FOUND", "UNREGISTERED", null, null, "TokenInvalid { Code = token_unregistered }")]
    [InlineData(403, "PERMISSION_DENIED", "SENDER_ID_MISMATCH", null, null, "TokenInvalid { Code = token_sender_mismatch }")]
    [InlineData(400, "INVALID_ARGUMENT", "INVALID_ARGUMENT", "message.token", null, "TokenInvalid { Code = token_invalid }")]
    [InlineData(400, "INVALID_ARGUMENT", "INVALID_ARGUMENT", "message.android.ttl", null, "PayloadInvalid { Code = payload_invalid }")]
    [InlineData(429, "RESOURCE_EXHAUSTED", "QUOTA_EXCEEDED", null, "120", "Transient { Code = fcm_quota_exceeded, RetryAfter = 00:02:00 }")]
    [InlineData(429, "RESOURCE_EXHAUSTED", "QUOTA_EXCEEDED", null, null, "Transient { Code = fcm_quota_exceeded, RetryAfter = 00:01:00 }")]
    [InlineData(503, "UNAVAILABLE", "UNAVAILABLE", null, "30", "Transient { Code = fcm_unavailable, RetryAfter = 00:00:30 }")]
    [InlineData(500, "INTERNAL", "INTERNAL", null, null, "Transient { Code = fcm_internal, RetryAfter =  }")]
    [InlineData(0, "rede", null, null, null, "Transient { Code = fcm_unavailable, RetryAfter =  }")]
    [InlineData(0, "tempo", null, null, null, "Transient { Code = fcm_timeout, RetryAfter =  }")]
    [InlineData(401, "UNAUTHENTICATED", "THIRD_PARTY_AUTH_ERROR", null, null, "AccountProblem { Code = fcm_third_party_auth }")]
    [InlineData(401, "UNAUTHENTICATED", null, null, null, "AccountProblem { Code = fcm_unauthenticated }")]
    [InlineData(403, "PERMISSION_DENIED", null, null, null, "AccountProblem { Code = fcm_permission_denied }")]
    public async Task Cada_resposta_do_FCM_tem_a_classificacao_da_tabela(
        int status, string grpc, string? fcmCode, string? field, string? retryAfter, string expected)
    {
        Func<HttpResponseMessage> fcm = grpc switch
        {
            "rede" => () => throw new HttpRequestException(ProviderEcho),
            "tempo" => () => throw new TaskCanceledException(ProviderEcho),
            _ => Error(status, grpc, fcmCode, field, retryAfter),
        };

        Assert.Equal(expected, (await SendAsync(fcm)).Result.ToString());
    }

    [Fact]
    public async Task Credencial_recusada_pelo_servidor_de_token_e_problema_de_conta_sem_chegar_ao_FCM()
    {
        var (result, factory) = await SendAsync(() => throw new InvalidOperationException("não chega aqui"), HttpStatusCode.BadRequest);

        Assert.Equal(new PushSendResult.AccountProblem("fcm_auth_failed"), result);
        Assert.Empty(factory.FcmRequests);
    }

    [Fact]
    public void So_aceita_credencial_de_conta_de_servico_com_chave_utilizavel()
    {
        Assert.True(FcmPushSender.AcceptsCredential(ServiceAccountJson));
        Assert.False(FcmPushSender.AcceptsCredential(ServiceAccountJson.Replace("service_account", "authorized_user", StringComparison.Ordinal)));
        Assert.False(FcmPushSender.AcceptsCredential("""{"type":"service_account","client_email":"a@b.c","private_key":"chave-quebrada"}"""));
    }
}
