namespace Helinho.Domain.Entities;

/// <summary>Os cinco gatilhos do push (ADR-0010 §5). Gravado em minúsculas; <see cref="Notice"/> fica fora do limite automático.</summary>
public enum PushTrigger
{
    EventNew,
    EventEnding,
    DailyQuests,
    Badge,
    Notice,
}

/// <summary>
/// Notificação dada a um aluno (ADR-0010 §12): não repetição por <see cref="RefKey"/> e limite diário por <see cref="LocalDay"/>
/// (dia de Brasília). Não guarda texto.
/// </summary>
public class PushNotification(Guid studentId, PushTrigger trigger, string refKey, DateOnly localDay, DateTimeOffset createdAt)
{
    public const int RefKeyMax = 80;

    public Guid Id { get; private set; } = Guid.NewGuid();

    public Guid StudentId { get; private set; } = Guard.Required(studentId, "Aluno");

    public PushTrigger Trigger { get; private set; } = Enum.IsDefined(trigger) ? trigger : throw new DomainException("Gatilho inválido.");

    public string RefKey { get; private set; } = Guard.MaxLength(Guard.Required(refKey, "Referência"), RefKeyMax, "Referência");

    public DateOnly LocalDay { get; private set; } = localDay;

    public DateTimeOffset CreatedAt { get; private set; } = createdAt.ToUniversalTime();
}

/// <summary>
/// Aviso manual (gatilho 5, ADR-0010 §7). <see cref="UnitId"/> nulo = todas as unidades (só o master).
/// <see cref="Body"/> fica nulo depois da limpeza de 30 dias; autor, datas e contagem ficam.
/// </summary>
public class PushNotice
{
    public const int BodyMax = 140;

    private PushNotice()
    {
    }

    public PushNotice(Guid authorUserId, Guid? unitId, string body, DateTimeOffset createdAt, DateTimeOffset sendAt)
    {
        if (unitId == Guid.Empty || sendAt < createdAt)
        {
            throw new DomainException("Unidade ou horário de envio inválido.");
        }

        AuthorUserId = Guard.Required(authorUserId, "Autor");
        UnitId = unitId;
        Body = Guard.MaxLength(Guard.Required(body, "Recado"), BodyMax, "Recado");
        CreatedAt = createdAt.ToUniversalTime();
        SendAt = sendAt.ToUniversalTime();
    }

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid AuthorUserId { get; private set; }
    public Guid? UnitId { get; private set; }
    public string? Body { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset SendAt { get; private set; }
    public DateTimeOffset? SentAt { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }
    public Guid? CancelledBy { get; private set; }
    public int? RecipientCount { get; private set; }

    /// <summary>
    /// A distribuição saiu (§7): quando e para quantos alunos. Idempotente: num reprocessamento o <c>SentAt</c> da primeira
    /// passada fica, e os alunos novos somam à contagem, sem apagar a anterior.
    /// </summary>
    public void MarkSent(DateTimeOffset now, int recipientCount)
    {
        var count = recipientCount >= 0 ? recipientCount : throw new DomainException("Contagem de alunos inválida.");
        SentAt ??= now.ToUniversalTime();
        RecipientCount = (RecipientCount ?? 0) + count;
    }

    /// <summary>Cancelado antes de sair (§7). Só vale enquanto a distribuição não começou; quem chama garante isso com a fila.</summary>
    public void Cancel(DateTimeOffset now, Guid by)
    {
        if (SentAt is not null || CancelledAt is not null)
        {
            throw new DomainException("O recado já saiu ou já foi cancelado.");
        }

        CancelledAt = now.ToUniversalTime();
        CancelledBy = Guard.Required(by, "Autor do cancelamento");
    }
}
