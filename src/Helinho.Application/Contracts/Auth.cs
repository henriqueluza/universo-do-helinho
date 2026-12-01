namespace Helinho.Application.Contracts;

/// <summary>POST /login (P1, contrato de 30/11/2026). `Username` (JSON `username`) aceita matrícula, usuário ou e-mail.</summary>
public sealed record LoginRequest(string Username, string Password);

/// <summary>POST /forgot-password (P23). `Username` aceita matrícula, usuário ou e-mail, como no login.</summary>
public sealed record ForgotPasswordRequest(string? Username);

/// <summary>Sem perfil junto, de propósito. `ExpiresAt` em UTC (P2, P7).</summary>
public sealed record LoginResponse(string Token, DateTime ExpiresAt, string UserId);
