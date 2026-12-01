namespace Helinho.Domain.Entities;

/// <summary>Curiosidade mostrada ao tocar no Helinho (P20); <see cref="Code"/> é o <c>id</c> do contrato.</summary>
public class Curiosity(string code, QuizType quizType, string text, bool isActive)
{
    public Guid Id { get; private set; } = Guid.NewGuid();

    public string Code { get; private set; } = Guard.Required(code, "Código");

    public QuizType QuizType { get; private set; } = quizType;

    public string Text { get; private set; } = Guard.Required(text, "Texto");

    public bool IsActive { get; private set; } = isActive;
}
