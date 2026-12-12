using System.Globalization;
using System.Text.Json;
using Helinho.Application.Abstractions;
using Helinho.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Application.Push;

/// <summary>
/// Tratador de <c>push.fanout</c> (ADR-0010 §8.1): resolve os destinatários, aplica janela, limite e prioridade (§6), grava
/// uma <see cref="PushNotification"/> por aluno e um <c>push.deliver</c> por aparelho. Não salva: o processador grava tudo
/// junto com a conclusão (ADR-0003 §6.6), inclusive no <c>Retry</c> do adiamento. O trabalhador não tem usuário, então os
/// filtros de unidade são ignorados de propósito; a unidade do aviso é aplicada aqui.
/// </summary>
public sealed class PushFanoutJob(IAppDbContext db, IJobQueue queue, IPushAvailability availability, TimeProvider time) : IJobHandler
{
    public const string PushOff = "push_off";
    public const string PayloadInvalid = "payload_invalid";
    public const string OutsideWindow = "outside_window";
    public const string NoSlot = "no_slot";

    /// <summary>§8.2: 3 tentativas, espera de 1 a 10 min, lote de 1, 60 s por item (centenas de alunos) e posse de 2 min.</summary>
    public static JobPolicy FanoutPolicy { get; } = new(
        MaxAttempts: 3, MinBackoff: TimeSpan.FromMinutes(1), MaxBackoff: TimeSpan.FromMinutes(10),
        BatchSize: 1, ItemTimeout: TimeSpan.FromSeconds(60), Lease: TimeSpan.FromMinutes(2));

    public IReadOnlyCollection<string> Types { get; } = [PushRules.FanoutJobType];

    public JobPolicy Policy => FanoutPolicy;

    public async Task<JobResult> HandleAsync(JobContext job, CancellationToken cancellationToken)
    {
        if (!availability.IsEnabled)
        {
            return new JobResult.Fail(PushOff); // §8.5: nada sai com o push desligado
        }

        if (Read(job.Payload) is not { } request)
        {
            return new JobResult.Fail(PayloadInvalid);
        }

        var (trigger, reference) = request;
        var now = time.GetUtcNow();
        if (!PushRules.IsInWindow(now))
        {
            // §6: fora da janela, evento novo e aviso esperam as 9h; os demais são descartados.
            return PushRules.WaitsForWindow(trigger)
                ? new JobResult.Retry(OutsideWindow, PushRules.DeferredUntil(trigger, now)) : new JobResult.Succeeded();
        }

        if (await AudienceAsync(trigger, reference, job.SubjectId, now, cancellationToken) is not { } audience)
        {
            return new JobResult.Succeeded(); // a condição não vale mais (evento encerrado, aviso cancelado): nada a enviar
        }

        var (refKey, day, limited) = (PushRules.RefKey(trigger, reference), PushRules.LocalDay(now), PushRules.CountsTowardDailyLimit(trigger));
        var candidates = await audience.Students
            .Where(s => s.GuardianApproved && db.PushTokens.Any(t => t.UserId == s.UserId))
            .Where(s => !db.PushNotifications.Any(n => n.StudentId == s.Id && n.Trigger == trigger && n.RefKey == refKey))
            .Select(s => new
            {
                s.Id,
                s.UserId,
                Busy = limited && db.PushNotifications.Count(n => n.StudentId == s.Id && n.LocalDay == day && n.Trigger != PushTrigger.Notice)
                    >= PushRules.DailyAutomaticLimit,
            })
            .ToListAsync(cancellationToken);
        var granted = candidates.Where(c => !c.Busy).ToList();
        var users = granted.Select(c => c.UserId).ToList();
        var tokens = await db.PushTokens.Where(t => users.Contains(t.UserId)).Select(t => new { t.Id, t.UserId }).ToListAsync(cancellationToken);
        foreach (var student in granted)
        {
            var notification = new PushNotification(student.Id, trigger, refKey, day, now);
            db.PushNotifications.Add(notification);
            foreach (var token in tokens.Where(t => t.UserId == student.UserId))
            {
                await queue.EnqueueAsync(PushRules.Deliver(notification.Id, token.Id, job.ExpiresAt, now), cancellationToken);
            }
        }

        audience.Notice?.MarkSent(now, granted.Count);

        // §6: evento novo sem vaga é adiado uma vez, para as 9h seguintes, se ainda estiver ativo nessa hora.
        var deferUntil = PushRules.DeferredUntil(trigger, now);
        return granted.Count < candidates.Count && PushRules.DefersWithoutSlot(trigger) && IsFirstWindow(job.CreatedAt, now)
               && audience.ActiveUntil > deferUntil
            ? new JobResult.Retry(NoSlot, deferUntil)
            : new JobResult.Succeeded();
    }

    /// <summary>Só a primeira janela depois da criação adia: na seguinte o trabalho já é o adiado, e quem não tem vaga fica sem.</summary>
    private static bool IsFirstWindow(DateTimeOffset createdAt, DateTimeOffset now) =>
        PushRules.LocalDay(now) == PushRules.LocalDay(PushRules.IsInWindow(createdAt) ? createdAt : PushRules.NextWindowStart(createdAt));

    private async Task<Audience?> AudienceAsync(PushTrigger trigger, string reference, Guid? subjectId, DateTimeOffset now, CancellationToken ct)
    {
        // ignora-filtro: o trabalhador da fila não tem usuário; o público de cada gatilho é filtrado abaixo (unidade do aviso).
        var students = db.Students.IgnoreQueryFilters();
        switch (trigger)
        {
            case PushTrigger.EventNew or PushTrigger.EventEnding:
                var eventId = Guid.Parse(reference);
                if (await db.LiveEvents.FirstOrDefaultAsync(e => e.Id == eventId && e.EndsAt > now, ct) is not { } ev)
                {
                    return null;
                }

                // §5, gatilho 2: só quem ainda não respondeu (com alternativa) ao tipo do evento desde que ele foi criado.
                return new(trigger == PushTrigger.EventNew ? students : students.Where(s => !db.QuizAnswers.Any(a =>
                    a.OptionKey != null && a.AnsweredAt >= ev.CreatedAt
                    && db.QuizSessions.Any(q => q.Id == a.SessionId && q.StudentId == s.Id && q.QuizType == ev.QuizType))), ev.EndsAt);
            case PushTrigger.DailyQuests:
                var day = DateOnly.ParseExact(reference, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (day != PushRules.LocalDay(now) || !await db.DailyQuests.AnyAsync(ct))
                {
                    return null; // lembrete de outro dia, ou sem missão cadastrada
                }

                // §5, gatilho 3: só quem não jogou no dia de Brasília.
                var (start, end) = (PushRules.At(day, TimeSpan.Zero), PushRules.At(day.AddDays(1), TimeSpan.Zero));
                return new(students.Where(s => !db.QuizAnswers.Any(a =>
                    a.AnsweredAt >= start && a.AnsweredAt < end && db.QuizSessions.Any(q => q.Id == a.SessionId && q.StudentId == s.Id))));
            case PushTrigger.Badge:
                return subjectId is { } studentId ? new(students.Where(s => s.Id == studentId)) : null;
            default:
                var noticeId = Guid.Parse(reference);
                // ignora-filtro: o trabalhador da fila não tem usuário; o aviso é lido pelo id que veio no payload.
                var notice = await db.PushNotices.IgnoreQueryFilters().FirstOrDefaultAsync(n => n.Id == noticeId && n.CancelledAt == null && n.SendAt <= now, ct);
                return notice is null ? null : new(notice.UnitId is { } unit ? students.Where(s => s.UnitId == unit) : students, Notice: notice);
        }
    }

    /// <summary>Payload <c>{"v":1,"trigger":…,"ref":…}</c> com a referência no formato do gatilho; qualquer outra coisa é recusada.</summary>
    private static (PushTrigger Trigger, string Reference)? Read(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object
            || !payload.TryGetProperty(PushRules.PayloadTrigger, out var code) || code.ValueKind != JsonValueKind.String
            || !payload.TryGetProperty(PushRules.PayloadRef, out var value) || value.ValueKind != JsonValueKind.String
            || PushRules.FromCode(code.GetString()) is not { } trigger || value.GetString() is not { } reference)
        {
            return null;
        }

        var valid = trigger switch
        {
            PushTrigger.Badge => PushRules.BadgeTitle(reference) is not null,
            PushTrigger.DailyQuests => DateOnly.TryParseExact(reference, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
            _ => Guid.TryParse(reference, out _),
        };
        return valid ? (trigger, reference) : null;
    }

    private sealed record Audience(IQueryable<Student> Students, DateTimeOffset? ActiveUntil = null, PushNotice? Notice = null);
}
