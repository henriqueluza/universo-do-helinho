namespace Helinho.Domain.Entities;

/// <summary>Curiosidade mostrada ao tocar no Helinho (P20); <see cref="Code"/> é o <c>id</c> do contrato.</summary>
public class Curiosity(string code, QuizType quizType, string text, bool isActive)
{
    public Guid Id { get; private set; } = Guid.NewGuid();

    public string Code { get; private set; } = Guard.Required(code, "Código");

    public QuizType QuizType { get; private set; } = quizType;

    public string Text { get; private set; } = Guard.Required(text, "Texto");

    public bool IsActive { get; private set; } = isActive;

    /// <summary>Limite do texto, igual à coluna do banco.</summary>
    public const int MaxTextLength = 500;

    /// <summary>Edita tipo e texto. O <see cref="Code"/> nunca muda: é o id que o jogo já conhece.</summary>
    public void Update(QuizType quizType, string text)
    {
        var clean = Guard.Required(text, "Texto");
        if (clean.Length > MaxTextLength)
        {
            throw new DomainException($"O texto deve ter no máximo {MaxTextLength} caracteres.");
        }

        QuizType = quizType;
        Text = clean;
    }

    public void SetActive(bool active) => IsActive = active;
}
