using System.Text.Json;
using FirebaseAdmin;
using FirebaseAdmin.Messaging;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Responses;
using Helinho.Application.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using GoogleHttpClientFactory = Google.Apis.Http.HttpClientFactory;

namespace Helinho.Infrastructure.Push;

/// <summary>
/// Adaptador do FCM HTTP v1 pelo SDK oficial <c>FirebaseAdmin</c> (ADR-0010 §4). Instância nomeada criada uma vez, aqui
/// dentro; credencial só de conta de serviço, vinda da variável, com o escopo do FCM e nada mais. Um envio por token.
/// O resultado segue a tabela do §4.2, com código do vocabulário fechado: nunca a mensagem do FCM nem o token.
/// O cliente HTTP é o do SDK (<see cref="GoogleHttpClientFactory"/>), cujo log vai para o registrador do Google, que
/// o servidor nunca liga; o <c>System.Net.Http.HttpClient</c> do host fica em <c>Warning</c> no appsettings.
/// </summary>
public sealed partial class FcmPushSender : IPushSender, IDisposable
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
    private readonly ILogger<FcmPushSender> _logger;

    /// <param name="httpClientFactory">Só os testes passam um, com <see cref="HttpMessageHandler"/> falso.</param>
    public FcmPushSender(
        IOptions<PushOptions> options, TimeProvider time, ILogger<FcmPushSender> logger, GoogleHttpClientFactory? httpClientFactory = null)
    {
        var factory = httpClientFactory ?? new GoogleHttpClientFactory();
        // O mesmo cliente busca o token OAuth e envia a mensagem: nos testes, nada sai para a rede.
        var credential = CredentialFactory.FromJson<ServiceAccountCredential>(options.Value.ServiceAccountJson)
            .ToGoogleCredential().CreateScoped(Scope).CreateWithHttpClientFactory(factory);
        _app = FirebaseApp.Create(
            new AppOptions { Credential = credential, ProjectId = options.Value.ProjectId, HttpClientFactory = factory }, AppName);
        _messaging = FirebaseMessaging.GetMessaging(_app);
        _time = time;
        _logger = logger;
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

    public async Task<PushSendResult> SendAsync(PushMessage message, CancellationToken cancellationToken)
    {
        try
        {
            var name = await _messaging.SendAsync(ToFcm(message), cancellationToken);
            return new PushSendResult.Sent(name);
        }
        catch (FirebaseMessagingException exception)
        {
            return Log(await ClassifyAsync(exception, cancellationToken));
        }
        catch (TokenResponseException exception)
        {
            // Falha ao obter o token OAuth: credencial errada ou revogada; 5xx do servidor de token é passageiro.
            return Log((int?)exception.StatusCode >= 500
                ? new PushSendResult.Transient("fcm_auth_unavailable")
                : new PushSendResult.AccountProblem("fcm_auth_failed"));
        }
        catch (HttpRequestException)
        {
            return Log(new PushSendResult.Transient("fcm_network"));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Log(new PushSendResult.Transient("fcm_timeout"));
        }
    }

    public void Dispose() => _app.Delete();

    private Message ToFcm(PushMessage message)
    {
        var ttl = message.ExpiresAt - _time.GetUtcNow();
        return new Message
        {
            // O jogo manda o token de registro do FCM (P24), não o FID: o campo certo é o token, que o SDK marca como
            // obsoleto em favor do FID. Trocar exige mudar o contrato do jogo (ADR-0010 §10).
#pragma warning disable CS0618
            Token = message.DeviceToken,
#pragma warning restore CS0618
            Notification = new Notification { Title = message.Title, Body = message.Body },
            Data = DataFields.ToDictionary(field => field, field => message.Data.GetValueOrDefault(field) ?? ""),
            Android = new AndroidConfig
            {
                CollapseKey = message.CollapseKey,
                TimeToLive = ttl < TimeSpan.Zero ? TimeSpan.Zero : ttl > MaxTtl ? MaxTtl : ttl,
            },
            Apns = new ApnsConfig
            {
                Headers = new Dictionary<string, string>
                {
                    ["apns-collapse-id"] = message.CollapseKey,
                    ["apns-expiration"] = message.ExpiresAt.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture),
                },
                Aps = new Aps(),
            },
        };
    }

    private async Task<PushSendResult> ClassifyAsync(FirebaseMessagingException exception, CancellationToken cancellationToken) =>
        exception.MessagingErrorCode switch
        {
            MessagingErrorCode.Unregistered => new PushSendResult.TokenInvalid("token_unregistered"),
            MessagingErrorCode.SenderIdMismatch => new PushSendResult.TokenInvalid("token_sender_mismatch"),
            MessagingErrorCode.QuotaExceeded => new PushSendResult.Transient("fcm_quota_exceeded", Max(RetryAfter(exception), MinQuotaWait)),
            MessagingErrorCode.ThirdPartyAuthError => new PushSendResult.AccountProblem("fcm_third_party_auth"),
            MessagingErrorCode.Unavailable => new PushSendResult.Transient("fcm_unavailable", RetryAfter(exception)),
            MessagingErrorCode.Internal => new PushSendResult.Transient("fcm_internal", RetryAfter(exception)),
            _ when exception.MessagingErrorCode == MessagingErrorCode.InvalidArgument || exception.ErrorCode == ErrorCode.InvalidArgument =>
                await ViolatesTokenAsync(exception, cancellationToken)
                    ? new PushSendResult.TokenInvalid("token_invalid")
                    : new PushSendResult.PayloadInvalid("payload_invalid"),
            _ when exception.ErrorCode == ErrorCode.Unauthenticated => new PushSendResult.AccountProblem("fcm_unauthenticated"),
            _ when exception.ErrorCode == ErrorCode.PermissionDenied => new PushSendResult.AccountProblem("fcm_permission_denied"),
            _ => new PushSendResult.Transient("fcm_unavailable", RetryAfter(exception)),
        };

    /// <summary>
    /// <c>INVALID_ARGUMENT</c> só é do token quando o <c>google.rpc.BadRequest</c> aponta <c>message.token</c>. O SDK já leu o
    /// corpo para memória e não descarta a resposta, então dá para ler de novo.
    /// </summary>
    private static async Task<bool> ViolatesTokenAsync(FirebaseMessagingException exception, CancellationToken cancellationToken)
    {
        if (exception.HttpResponse?.Content is not { } content) return false;
        try
        {
            using var body = JsonDocument.Parse(await content.ReadAsStringAsync(cancellationToken));
            return body.RootElement.TryGetProperty("error", out var error)
                && error.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array
                && details.EnumerateArray().Any(detail =>
                    detail.ValueKind == JsonValueKind.Object
                    && detail.TryGetProperty("fieldViolations", out var violations) && violations.ValueKind == JsonValueKind.Array
                    && violations.EnumerateArray().Any(violation =>
                        violation.ValueKind == JsonValueKind.Object
                        && violation.TryGetProperty("field", out var field) && field.ValueKind == JsonValueKind.String
                        && field.GetString() == "message.token"));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ObjectDisposedException)
        {
            return false;
        }
    }

    private TimeSpan? RetryAfter(FirebaseException exception)
    {
        var header = exception.HttpResponse?.Headers.RetryAfter;
        TimeSpan? wait = header?.Delta ?? (header?.Date is { } date ? date - _time.GetUtcNow() : null);
        return wait > TimeSpan.Zero ? wait : null;
    }

    private static TimeSpan Max(TimeSpan? wait, TimeSpan minimum) => wait is { } value && value > minimum ? value : minimum;

    private PushSendResult Log(PushSendResult result)
    {
        switch (result)
        {
            case PushSendResult.PayloadInvalid(var code):
                LogRejected(_logger, code);
                break;
            case PushSendResult.AccountProblem(var code):
                LogRejected(_logger, code);
                break;
            case PushSendResult.Transient(var code, _):
                LogTransient(_logger, code);
                break;
        }

        return result;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "FCM recusou o envio: {Code}.")]
    private static partial void LogRejected(ILogger logger, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "FCM indisponível: {Code}.")]
    private static partial void LogTransient(ILogger logger, string code);
}
