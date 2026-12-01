using Helinho.Application.Abstractions;

namespace Helinho.IntegrationTests;

/// <summary>Usuário fixo dos testes do Painel Recreio: papel e unidade escolhidos pelo teste.</summary>
internal sealed record FakeUser(string Role, Guid? UnitId) : ICurrentUser
{
    public bool IsAuthenticated => true;
    public Guid? UserId => null;
    public bool IsInRole(string role) => role == Role;
}

/// <summary>Relógio fixo dos testes do Painel Recreio.</summary>
internal sealed record FixedClock(DateTimeOffset UtcNow) : IClock;
