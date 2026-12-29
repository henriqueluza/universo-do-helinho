using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using FirebaseAdmin;
using FirebaseAdmin.Messaging;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Responses;
using Helinho.Application.Abstractions;
using Microsoft.Extensions.Options;
using GoogleHttpClientFactory = Google.Apis.Http.HttpClientFactory;
using Result = Helinho.Application.Abstractions.PushSendResult;

namespace Helinho.Infrastructure.Push;

/// <summary>
/// FCM HTTP v1 pelo SDK <c>FirebaseAdmin</c> (ADR-0010 §4): instância nomeada, credencial só de conta de serviço com o escopo
/// do FCM, um envio por token e a tabela do §4.2 com código do vocabulário fechado. Não loga; o log do cliente do SDK vai
/// para o registrador do Google, que o servidor nunca liga (e <c>System.Net.Http.HttpClient</c> fica em <c>Warning</c>).
/// </summary>
public sealed class FcmPushSender : IPushSender, IDisposable
{
    public const string AppName = "helinho-push";
    public const string Scope = "https://www.googleapis.com/auth/firebase.messaging";

    /// <summary>Os quatro campos da P24 (ADR-0010 §10): vão sempre, com <c>""</c> quando não se aplicam.</summary>
    public static readonly string[] DataFields = ["type", "screen", "quiz_type", "ref"];

    private static readonly TimeSpan MaxTtl = TimeSpan.FromDays(28);
    private static readonly TimeSpan MinQuotaWait = TimeSpan.FromMinutes(1);

    private readonly FirebaseApp _app;
    private readonly FirebaseMessaging _messaging;
    private readonly TimeProvider _time;
    private int _disposed;

    /// <param name="httpClientFactory">Só os testes passam um, com <see cref="HttpMessageHandler"/> falso.</param>
    public FcmPushSender(IOptions<PushOptions> options, TimeProvider time, GoogleHttpClientFactory? httpClientFactory = null)
    {
        var factory = httpClientFactory ?? new GoogleHttpClientFactory();
        // O mesmo cliente busca o token OAuth e envia a mensagem: nos testes, nada sai para a rede.
        var credential = CredentialFactory.FromJson<ServiceAccountCredential>(options.Value.ServiceAccountJson)
            .ToGoogleCredential().CreateScoped(Scope).CreateWithHttpClientFactory(factory);
        _app = FirebaseApp.Create(
            new AppOptions { Credential = credential, ProjectId = options.Value.ProjectId, HttpClientFactory = factory }, AppName);
        _messaging = FirebaseMessaging.GetMessaging(_app);
        _time = time;
    }

    /// <summary>Se o JSON vira uma <see cref="ServiceAccountCredential"/>. A exceção não sai daqui: pode citar a chave.</summary>
    public static bool AcceptsCredential(string json)
    {
        try
        {
            return CredentialFactory.FromJson<ServiceAccountCredential>(json) is not null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public async Task<Result> SendAsync(PushMessage message, CancellationToken cancellationToken)
    {
        try
        {
            return new Result.Sent(await _messaging.SendAsync(ToFcm(message), cancellationToken));
        }
        catch (FirebaseMessagingException exception)
        {
            return await ClassifyAsync(exception, cancellationToken);
        }
        catch (TokenResponseException exception)
        {
            // Token OAuth recusado: credencial errada ou revogada; 5xx do servidor de token é passageiro.
            return (int?)exception.StatusCode >= 500 ? new Result.Transient("fcm_auth_unavailable") : new Result.AccountProblem("fcm_auth_failed");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new Result.Transient("fcm_timeout");
        }
    }

    public void Dispose()
    {
        // O contêiner chega aqui por dois registros (o adaptador e a porta IPushSender): só o primeiro apaga.
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _app.Delete();
        }
    }

    private Message ToFcm(PushMessage message)
    {
        var ttl = message.ExpiresAt - _time.GetUtcNow();
        return new Message
        {
            // O jogo manda o token de registro do FCM (P24), não o FID que o SDK sugere no lugar: trocar muda o contrato.
#pragma warning disable CS0618
            Token = message.DeviceToken,
#pragma warning restore CS0618
            Notification = new Notification { Title = message.Title, Body = message.Body },
            Data = DataFields.ToDictionary(field => field, field => message.Data.GetValueOrDefault(field) ?? ""),
            Android = new AndroidConfig { CollapseKey = message.CollapseKey, TimeToLive = ttl < TimeSpan.Zero ? TimeSpan.Zero : ttl > MaxTtl ? MaxTtl : ttl },
            Apns = new ApnsConfig
            {
                Headers = new Dictionary<string, string>
                {
                    ["apns-collapse-id"] = message.CollapseKey,
                    ["apns-expiration"] = message.ExpiresAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
                },
                Aps = new Aps(),
            },
        };
    }

    private async Task<Result> ClassifyAsync(FirebaseMessagingException exception, CancellationToken cancellationToken) =>
        exception.MessagingErrorCode switch
        {
            MessagingErrorCode.Unregistered => new Result.TokenInvalid("token_unregistered"),
            MessagingErrorCode.SenderIdMismatch => new Result.TokenInvalid("token_sender_mismatch"),
            MessagingErrorCode.QuotaExceeded => new Result.Transient("fcm_quota_exceeded", RetryAfter(exception) is { } wait && wait > MinQuotaWait ? wait : MinQuotaWait),
            MessagingErrorCode.ThirdPartyAuthError => new Result.AccountProblem("fcm_third_party_auth"),
            MessagingErrorCode.Internal => new Result.Transient("fcm_internal", RetryAfter(exception)),
            _ when exception.ErrorCode == ErrorCode.InvalidArgument => await ViolatesTokenAsync(exception, cancellationToken)
                ? new Result.TokenInvalid("token_invalid")
                : new Result.PayloadInvalid("payload_invalid"),
            _ when exception.ErrorCode == ErrorCode.Unauthenticated => new Result.AccountProblem("fcm_unauthenticated"),
            _ when exception.ErrorCode == ErrorCode.PermissionDenied => new Result.AccountProblem("fcm_permission_denied"),
            _ => new Result.Transient("fcm_unavailable", RetryAfter(exception)), // UNAVAILABLE, falha de rede e o que mais vier
        };

    /// <summary><c>INVALID_ARGUMENT</c> é do token se o <c>BadRequest</c> aponta <c>message.token</c> (o SDK deixa o corpo em memória).</summary>
    private static async Task<bool> ViolatesTokenAsync(FirebaseException exception, CancellationToken cancellationToken)
    {
        try
        {
            var body = exception.HttpResponse is { } response ? await response.Content.ReadAsStringAsync(cancellationToken) : "{}";
            var details = JsonNode.Parse(body)?["error"]?["details"]?.AsArray() ?? [];
            return details.Any(detail =>
                detail?["fieldViolations"]?.AsArray().Any(violation => violation?["field"]?.GetValue<string>() == "message.token") == true);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ObjectDisposedException)
        {
            return false;
        }
    }

    private TimeSpan? RetryAfter(FirebaseException exception)
    {
        var header = exception.HttpResponse?.Headers.RetryAfter;
        var wait = header?.Delta ?? header?.Date - _time.GetUtcNow();
        return wait > TimeSpan.Zero ? wait : null;
    }
}
