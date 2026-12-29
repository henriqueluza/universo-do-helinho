using System.Text.Json;
using System.Text.RegularExpressions;
using Helinho.Application.Push;

namespace Helinho.Infrastructure.Push;

/// <summary>
/// <c>Push:Provider</c>, <c>Push:Fcm:ProjectId</c>, <c>Push:Fcm:ServiceAccountJson</c> (ADR-0010 §9) e <c>Push:NoticeDailyLimit</c> (§6). O padrão do código é
/// <c>Fake</c>. É classe, não record: não tem <c>ToString</c> que imprima a credencial.
/// </summary>
public sealed partial class PushOptions
{
    public const string Fake = "Fake";
    public const string Fcm = "Fcm";
    public const string Off = "Off";
    public const int NoticeDailyLimitMax = 100;

    public string Provider { get; set; } = Fake;
    public string ProjectId { get; set; } = "";
    public string ServiceAccountJson { get; set; } = "";

    /// <summary>Avisos manuais por unidade por dia (ADR-0010 §6). Só a homologação sobe isso, para teste.</summary>
    public int NoticeDailyLimit { get; set; } = CreateNotice.DailyLimit;

    public bool UsesFcm => Is(Fcm);
    public bool IsOff => Is(Off);

    /// <summary>Erros de configuração. Cada mensagem começa pela variável e nunca traz o valor.</summary>
    public IEnumerable<string> Errors()
    {
        (bool Invalid, string Message)[] rules =
        [
            (!Is(Fake) && !UsesFcm && !IsOff, "Push:Provider deve ser Fake, Fcm ou Off."),
            (NoticeDailyLimit is < 1 or > NoticeDailyLimitMax, $"Push:NoticeDailyLimit deve ser um inteiro de 1 a {NoticeDailyLimitMax}."),
            (UsesFcm && !ProjectIdPattern().IsMatch(ProjectId),
                "Push:Fcm:ProjectId é obrigatório com Push:Provider=Fcm e precisa ser o id de um projeto Firebase."),
            (UsesFcm && !IsServiceAccount(ServiceAccountJson),
                "Push:Fcm:ServiceAccountJson é obrigatório com Push:Provider=Fcm e precisa ser o JSON de uma conta de serviço (type service_account, com client_email e private_key)."),
        ];
        return rules.Where(rule => rule.Invalid).Select(rule => rule.Message);
    }

    private bool Is(string provider) => string.Equals(Provider, provider, StringComparison.OrdinalIgnoreCase);

    /// <summary>A mensagem da <see cref="JsonException"/> não sai daqui: ela pode citar trechos da chave.</summary>
    private static bool IsServiceAccount(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object && Text(root, "type") == "service_account"
                && Text(root, "client_email").Length > 0 && Text(root, "private_key").Length > 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    /// <summary>A mesma regra do Terraform (ADR-0010 §9).</summary>
    [GeneratedRegex(@"\A[a-z][a-z0-9-]{4,28}[a-z0-9]\z")]
    private static partial Regex ProjectIdPattern();
}
