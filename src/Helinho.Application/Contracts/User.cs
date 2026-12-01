namespace Helinho.Application.Contracts;

public sealed record PerformanceItem(string QuizType, double Percentage);

/// <summary>GET /user/stats.</summary>
public sealed record UserStatsResponse(
    IReadOnlyList<PerformanceItem> Performance, int AnsweredQuestions, double CorrectAverageQuestions);

public sealed record BadgeItem(string Id, string Title, bool Unlocked, string Visual);

/// <summary>GET /user/badges?page=1 (P11). `page` é query, sem DTO de requisição.</summary>
public sealed record BadgesResponse(IReadOnlyList<BadgeItem> Badges, int Page, int TotalPages);

/// <summary>Item do inventário; <c>slot</c> é o encaixe do avatar (P19) e vem <c>""</c> em item gravado antes dos slots.</summary>
public sealed record InventoryItem(string Id, string Name, string Type, string Slot);

/// <summary>Corpo do POST /user/inventory (mesmo formato do GET).</summary>
public sealed record InventoryRequest(IReadOnlyList<InventoryItem> Selected);

/// <summary>GET /user/inventory e resposta do POST (P10).</summary>
public sealed record InventoryResponse(IReadOnlyList<InventoryItem> Selected);
