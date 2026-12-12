using System.Globalization;
using Helinho.Application.Abstractions;
using Helinho.Domain;
using Helinho.Domain.Entities;

namespace Helinho.Application.Push;

/// <summary>Título e corpo de uma notificação; os limites são os do ADR-0010 §5.</summary>
public sealed record PushText(string Title, string Body);

/// <summary>
/// Regras do push (ADR-0010 §5, §6 e §8). PROPOSTA: janela, limite, prioridade, horários e textos foram decididos sem a
/// contratante (ADR-0010 §14); mudar é um PR pequeno, sem migração. Nenhum texto recebe dado do aluno: entram só o rótulo
/// do tipo de quiz (vocabulário fechado) e o título da conquista do <see cref="BadgeCatalog"/>.
/// </summary>
public static class PushRules
{
    public const string FanoutJobType = "push.fanout";
    public const string DeliverJobType = "push.deliver";
    public const string PayloadTrigger = "trigger";
    public const string PayloadRef = "ref";
    public const string PayloadNotificationId = "notificationId";
    public const int TitleMax = 65;
    public const int BodyMax = 140;

    /// <summary>PROPOSTA (§6): uma notificação automática (gatilhos 1 a 4) por aluno por dia de Brasília.</summary>
    public const int DailyAutomaticLimit = 1;

    /// <summary>PROPOSTA (§6): horário de Brasília fixo, UTC−3, sem horário de verão.</summary>
    public static readonly TimeSpan BrasiliaOffset = TimeSpan.FromHours(-3);

    /// <summary>PROPOSTA (§6): janela de envio das 9h (inclusive) às 19h (exclusive), todos os dias.</summary>
    public static readonly TimeSpan WindowStart = TimeSpan.FromHours(9);

    public static readonly TimeSpan WindowEnd = TimeSpan.FromHours(19);

    /// <summary>PROPOSTA (§6): distância entre os adiados que ficam prontos às 9h, na ordem de prioridade.</summary>
    public static readonly TimeSpan PrioritySpacing = TimeSpan.FromSeconds(30);

    /// <summary>§8.2: o aviso manual vale 24 horas depois do envio; a entrega nunca passa de 24 horas.</summary>
    public static readonly TimeSpan NoticeLifetime = TimeSpan.FromHours(24);

    public static readonly TimeSpan DeliverMaxLifetime = TimeSpan.FromHours(24);

    public static DateOnly LocalDay(DateTimeOffset instant) => DateOnly.FromDateTime(instant.ToOffset(BrasiliaOffset).DateTime);

    /// <summary>O instante <paramref name="time"/> de Brasília do dia <paramref name="day"/>, em UTC (o Npgsql só grava UTC).</summary>
    public static DateTimeOffset At(DateOnly day, TimeSpan time) =>
        new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), BrasiliaOffset).Add(time).ToUniversalTime();

    public static bool IsInWindow(DateTimeOffset instant) =>
        instant.ToOffset(BrasiliaOffset).TimeOfDay is var time && time >= WindowStart && time < WindowEnd;

    /// <summary>9h de hoje se ainda não deu 9h; senão, 9h do dia seguinte.</summary>
    public static DateTimeOffset NextWindowStart(DateTimeOffset instant)
    {
        var day = LocalDay(instant);
        return instant < At(day, WindowStart) ? At(day, WindowStart) : At(day.AddDays(1), WindowStart);
    }

    /// <summary>§6: 1. evento novo, 2. evento terminando, 3. conquista, 4. lembrete. O aviso manual não disputa vaga.</summary>
    public static int Priority(PushTrigger trigger) => trigger switch
    {
        PushTrigger.EventNew or PushTrigger.Notice => 1,
        PushTrigger.EventEnding => 2,
        PushTrigger.Badge => 3,
        PushTrigger.DailyQuests => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(trigger)),
    };

    public static bool CountsTowardDailyLimit(PushTrigger trigger) => trigger != PushTrigger.Notice;

    /// <summary>§6: fora da janela, evento novo e aviso esperam as 9h; os demais são descartados.</summary>
    public static bool WaitsForWindow(PushTrigger trigger) => trigger is PushTrigger.EventNew or PushTrigger.Notice;

    /// <summary>§6: só o evento novo sem vaga no dia é adiado, uma vez.</summary>
    public static bool DefersWithoutSlot(PushTrigger trigger) => trigger == PushTrigger.EventNew;

    /// <summary>Quando sai o que foi adiado: o próximo início de janela, 30 s a mais por posição na prioridade (§6).</summary>
    public static DateTimeOffset DeferredUntil(PushTrigger trigger, DateTimeOffset instant) =>
        NextWindowStart(instant) + (PrioritySpacing * (Priority(trigger) - 1));

    /// <summary>Validade da distribuição (§8.2): evento até o fim dele; lembrete e conquista até as 19h do dia; aviso, envio + 24 h.</summary>
    public static DateTimeOffset FanoutExpiresAt(
        PushTrigger trigger, DateTimeOffset now, DateTimeOffset? eventEndsAt = null, DateTimeOffset? noticeSendAt = null) => trigger switch
        {
            PushTrigger.EventNew or PushTrigger.EventEnding => eventEndsAt ?? throw new ArgumentNullException(nameof(eventEndsAt)),
            PushTrigger.DailyQuests or PushTrigger.Badge => At(LocalDay(now), WindowEnd),
            PushTrigger.Notice => (noticeSendAt ?? throw new ArgumentNullException(nameof(noticeSendAt))) + NoticeLifetime,
            _ => throw new ArgumentOutOfRangeException(nameof(trigger)),
        };

    /// <summary>Código do gatilho no payload e na coluna <c>PushNotifications.Trigger</c>.</summary>
    public static string Code(PushTrigger trigger) => trigger switch
    {
        PushTrigger.EventNew => "event_new",
        PushTrigger.EventEnding => "event_ending",
        PushTrigger.DailyQuests => "daily_quests",
        PushTrigger.Badge => "badge",
        PushTrigger.Notice => "notice",
        _ => throw new ArgumentOutOfRangeException(nameof(trigger)),
    };

    public static PushTrigger? FromCode(string? code) =>
        Enum.GetValues<PushTrigger>().Where(t => Code(t) == code).Select(t => (PushTrigger?)t).FirstOrDefault();

    /// <summary>
    /// Chave de não repetição (§5): <c>event-new:{id}</c>, <c>event-ending:{id}</c>, <c>daily-quests:{aaaa-mm-dd}</c>,
    /// <c>badge:{código}</c>, <c>notice:{id}</c>.
    /// </summary>
    public static string RefKey(PushTrigger trigger, string reference) => $"{Code(trigger).Replace('_', '-')}:{reference}";

    /// <summary>
    /// Pedido de <c>push.fanout</c> (§8.1): payload <c>{"v":1,"trigger":…,"ref":…}</c> e mais nada, chave
    /// <c>push.fanout:&lt;RefKey&gt;</c>. A conquista é de um aluno só: a chave dela leva o id dele (<paramref name="subjectId"/>),
    /// senão a conquista de um aluno barraria a do outro. Exige <paramref name="expiresAt"/> &gt; <paramref name="now"/> e lança
    /// se não: quem chama confere, ou usa <see cref="FanoutOrNull"/>.
    /// </summary>
    public static JobRequest Fanout(PushTrigger trigger, string reference, Guid? subjectId, DateTimeOffset expiresAt, DateTimeOffset now)
    {
        var payload = new JobPayload().WithCode(PayloadTrigger, Code(trigger));
        payload = trigger switch
        {
            PushTrigger.Badge => payload.WithCode(PayloadRef, BadgeTitle(reference) is null ? throw BadgeOutsideCatalog(nameof(reference)) : reference),
            PushTrigger.DailyQuests => payload.WithDate(PayloadRef, DateOnly.ParseExact(reference, "yyyy-MM-dd", CultureInfo.InvariantCulture)),
            _ => payload.WithId(PayloadRef, Guid.Parse(reference)),
        };
        var key = $"{FanoutJobType}:{RefKey(trigger, reference)}";
        return new JobRequest(FanoutJobType, subjectId, payload, expiresAt - now,
            trigger == PushTrigger.Badge ? $"{key}:{subjectId ?? throw new ArgumentNullException(nameof(subjectId))}" : key);
    }

    /// <summary>
    /// Como <see cref="Fanout"/>, mas devolve nulo em vez de lançar quando o pedido nasceria vencido ou quando é conquista fora
    /// da janela (§6: descartada). É a entrada dos gatilhos gravados junto com outra regra, como a resposta do quiz: o aviso some,
    /// a resposta não quebra.
    /// </summary>
    public static JobRequest? FanoutOrNull(PushTrigger trigger, string reference, Guid? subjectId, DateTimeOffset expiresAt, DateTimeOffset now) =>
        expiresAt > now && (trigger != PushTrigger.Badge || IsInWindow(now)) ? Fanout(trigger, reference, subjectId, expiresAt, now) : null;

    /// <summary>
    /// Pedido de <c>push.deliver</c> (§8.1): um por aparelho, com a validade da distribuição limitada a 24 horas. Exige
    /// <paramref name="fanoutExpiresAt"/> &gt; <paramref name="now"/>; o tratador da distribuição só roda antes da validade.
    /// </summary>
    public static JobRequest Deliver(Guid notificationId, Guid pushTokenId, DateTimeOffset fanoutExpiresAt, DateTimeOffset now) =>
        new(DeliverJobType, pushTokenId, new JobPayload().WithId(PayloadNotificationId, notificationId),
            TimeSpan.FromTicks(Math.Min((fanoutExpiresAt - now).Ticks, DeliverMaxLifetime.Ticks)),
            $"{DeliverJobType}:{notificationId}:{pushTokenId}");

    /// <summary>Rótulo de exibição do <c>quiz_type</c> (§5).</summary>
    public static string QuizTypeLabel(QuizType type) => type switch
    {
        QuizType.Ambiental => "Ambiental",
        QuizType.Conhecimento => "Conhecimento",
        QuizType.Esportivo => "Esportivo",
        QuizType.Cultural => "Cultural",
        QuizType.Diversidade => "Diversidade",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>Título da conquista, só do catálogo fechado; nulo para código desconhecido.</summary>
    public static string? BadgeTitle(string? code) => BadgeCatalog.All.FirstOrDefault(b => b.Code == code).Title;

    /// <summary>PROPOSTA (§5): texto fixo de cada gatilho automático. Não há parâmetro de aluno: nome e matrícula não cabem.</summary>
    public static PushText Text(PushTrigger trigger, QuizType? quizType = null, string? badgeCode = null) => trigger switch
    {
        PushTrigger.EventNew => new("Evento novo no Universo do Helinho!",
            $"Os quizzes de {Label(quizType)} valem mais por tempo limitado. Vem jogar!"),
        PushTrigger.EventEnding => new("O evento está acabando!",
            $"Faltam poucas horas para o evento de {Label(quizType)}. Ainda dá tempo de jogar."),
        PushTrigger.DailyQuests => new("Suas missões de hoje estão esperando", "Complete as missões do dia e ganhe XP extra."),
        PushTrigger.Badge => new("Conquista nova!",
            $"Você desbloqueou \"{BadgeTitle(badgeCode) ?? throw BadgeOutsideCatalog(nameof(badgeCode))}\". Veja no seu perfil."),
        _ => throw new ArgumentException("O aviso manual tem o corpo escrito no painel: use NoticeTitle.", nameof(trigger)),
    };

    /// <summary>PROPOSTA (§5): título fixo do aviso manual; o corpo vem de <c>PushNotices</c>.</summary>
    public static string NoticeTitle(bool allUnits) => allUnits ? "Recado do Universo do Helinho" : "Recado da sua unidade";

    private static ArgumentException BadgeOutsideCatalog(string parameter) => new("Conquista fora do catálogo.", parameter);

    private static string Label(QuizType? type) =>
        QuizTypeLabel(type ?? throw new ArgumentNullException(nameof(type), "O texto do evento precisa do tipo de quiz."));
}
