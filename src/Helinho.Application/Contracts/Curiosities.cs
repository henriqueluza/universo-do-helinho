namespace Helinho.Application.Contracts;

public sealed record CuriosityItem(string Id, string QuizType, string Text);

public sealed record CuriositiesResponse(IReadOnlyList<CuriosityItem> Curiosities);
