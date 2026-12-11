namespace Helinho.Domain.Entities;

/// <summary>Evento destaca um único tipo de quiz existente. <see cref="CreatedAt"/> é a régua do gatilho 2 do push (ADR-0010 §5).</summary>
public class LiveEvent(string title, string subtitle, QuizType quizType, DateTimeOffset endsAt, DateTimeOffset createdAt)
{
    public Guid Id { get; private set; } = Guid.NewGuid();

    public string Title { get; private set; } = Guard.Required(title, "Título");

    public string Subtitle { get; private set; } = subtitle ?? "";

    public QuizType QuizType { get; private set; } = quizType;

    public DateTimeOffset EndsAt { get; private set; } = endsAt;

    public DateTimeOffset CreatedAt { get; private set; } = createdAt.ToUniversalTime();
}

/// <summary>Tipo interno da missão (P21); não vai no payload do jogo.</summary>
public enum QuestKind
{
    /// <summary>Responder N perguntas (toda resposta com alternativa soma).</summary>
    Answer,

    /// <summary>Acertar N perguntas (só acerto soma).</summary>
    Correct,

    /// <summary>Acertar N seguidas (guarda a maior sequência de acertos do dia).</summary>
    Streak,
}

/// <summary>Missão diária; <see cref="QuizType"/> nulo é missão genérica (P6).</summary>
public class DailyQuest(string title, int target, int rewardXp, QuizType? quizType, QuestKind kind = QuestKind.Answer)
{
    /// <summary>Máximo de missões cadastradas (P21): o jogo trava a expectativa em três cartões.</summary>
    public const int MaxCount = 3;

    public Guid Id { get; private set; } = Guid.NewGuid();

    public string Title { get; private set; } = Guard.Required(title, "Título");

    public int Target { get; private set; } = target > 0 ? target : throw new DomainException("Meta deve ser positiva.");

    public int RewardXp { get; private set; } = rewardXp;

    public QuizType? QuizType { get; private set; } = quizType;

    public QuestKind Kind { get; private set; } = Enum.IsDefined(kind) ? kind : throw new DomainException("Tipo de missão inválido.");

    /// <summary>Edição pelo painel: meta e recompensa positivas; tipo de quiz nulo grava missão genérica.</summary>
    public void Update(string title, int target, int rewardXp, QuizType? quizType, QuestKind kind)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new DomainException("Tipo de missão inválido.");
        }

        var validTitle = Guard.Required(title, "Título");
        if (target <= 0)
        {
            throw new DomainException("Meta deve ser positiva.");
        }

        if (rewardXp <= 0)
        {
            throw new DomainException("Recompensa deve ser positiva.");
        }

        Title = validTitle;
        Target = target;
        RewardXp = rewardXp;
        QuizType = quizType;
        Kind = kind;
    }
}

public class QuestProgress(Guid studentId, Guid questId, DateOnly day, int current)
{
    public Guid Id { get; private set; } = Guid.NewGuid();

    public Guid StudentId { get; private set; } = studentId;

    public Guid QuestId { get; private set; } = questId;

    public DateOnly Day { get; private set; } = day;

    public int Current { get; private set; } = current;

    /// <summary>Soma uma resposta ao progresso, sem passar da meta.</summary>
    public void Advance(int target) => Current = Math.Min(target, Current + 1);

    /// <summary>
    /// Registra uma resposta com alternativa conforme o tipo (P21): <c>Answer</c> soma toda resposta; <c>Correct</c> só acerto;
    /// <c>Streak</c> guarda a maior sequência de acertos do dia (<paramref name="dayRun"/>), sem passar da meta.
    /// </summary>
    public void Record(QuestKind kind, int target, bool isCorrect, int dayRun)
    {
        switch (kind)
        {
            case QuestKind.Answer:
                Advance(target);
                break;
            case QuestKind.Correct when isCorrect:
                Advance(target);
                break;
            case QuestKind.Streak:
                Current = Math.Min(target, Math.Max(Current, dayRun));
                break;
        }
    }
}

public class Badge(string code, string title, string visual)
{
    public Guid Id { get; private set; } = Guid.NewGuid();

    /// <summary>Identificador do contrato (`id`), ex.: primeiro-passo.</summary>
    public string Code { get; private set; } = Guard.Required(code, "Código");

    public string Title { get; private set; } = Guard.Required(title, "Título");

    public string Visual { get; private set; } = visual ?? "";
}

public class StudentBadge(Guid studentId, Guid badgeId, DateTimeOffset unlockedAt)
{
    public Guid Id { get; private set; } = Guid.NewGuid();

    public Guid StudentId { get; private set; } = studentId;

    public Guid BadgeId { get; private set; } = badgeId;

    public DateTimeOffset UnlockedAt { get; private set; } = unlockedAt;
}

/// <summary>
/// Item de customização escolhido pelo aluno (`selected` do inventário). <see cref="Slot"/> é o encaixe do avatar (P19);
/// item gravado antes dos slots tem <c>""</c>.
/// </summary>
public class InventoryItem(Guid studentId, string itemId, string name, string type, string slot)
{
    public Guid Id { get; private set; } = Guid.NewGuid();

    public Guid StudentId { get; private set; } = studentId;

    public string ItemId { get; private set; } = Guard.Required(itemId, "Item");

    public string Name { get; private set; } = Guard.Required(name, "Nome");

    public string Type { get; private set; } = Guard.Required(type, "Tipo");

    public string Slot { get; private set; } = slot?.Trim() ?? "";
}
