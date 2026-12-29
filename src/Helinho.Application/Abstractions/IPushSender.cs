namespace Helinho.Application.Abstractions;

/// <summary>Porta do push (ADR-0010 §4.3). Sem tipo do SDK: o adaptador do FCM fica na infraestrutura.</summary>
public interface IPushSender
{
    Task<PushSendResult> SendAsync(PushMessage message, CancellationToken cancellationToken);
}

/// <summary>Uma notificação para um aparelho. O <see cref="ToString"/> não mostra token nem texto: o objeto pode cair num log.</summary>
public sealed record PushMessage(
    string DeviceToken, string Platform, string Title, string Body,
    IReadOnlyDictionary<string, string> Data, string CollapseKey, DateTimeOffset ExpiresAt)
{
    public override string ToString() => $"PushMessage {{ Platform = {Platform}, CollapseKey = {CollapseKey} }}";
}

/// <summary>Resultado classificado do envio (ADR-0010 §4.2). Os códigos são do vocabulário fechado do ADR, nunca a mensagem do provedor.</summary>
public abstract record PushSendResult
{
    private PushSendResult()
    {
    }

    public sealed record Sent(string ExternalId) : PushSendResult;

    public sealed record TokenInvalid(string Code) : PushSendResult;

    public sealed record PayloadInvalid(string Code) : PushSendResult;

    public sealed record Transient(string Code, TimeSpan? RetryAfter = null) : PushSendResult;

    public sealed record AccountProblem(string Code) : PushSendResult;
}

/// <summary>
/// Se o push está ligado neste ambiente (ADR-0010 §8.5). Falso com <c>Push:Provider=Off</c>: os gatilhos não enfileiram,
/// o relógio não roda e a tela de avisos fica sem formulário. Leva também o limite diário de avisos manuais do ambiente.
/// </summary>
public interface IPushAvailability
{
    bool IsEnabled { get; }

    /// <summary>Avisos manuais por unidade por dia (ADR-0010 §6). O padrão é o da regra; <c>Push:NoticeDailyLimit</c> muda por ambiente.</summary>
    int NoticeDailyLimit => Push.CreateNotice.DailyLimit;
}
