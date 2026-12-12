using Helinho.Application.Abstractions;
using Helinho.Application.Push;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Helinho.IntegrationTests;

/// <summary>Issue #511 (parte de #458): quantos alunos recebem o aviso manual (ADR-0010 §7). Sem host web, banco próprio por teste.</summary>
[Collection(PostgresCollection.Name)]
public class AvisosAlcanceTests(PostgresFixture postgres)
{
    private readonly string _database = $"alcance_{Guid.NewGuid():N}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private AppDbContext NewContext(ICurrentUser user) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = _database }.ConnectionString).Options, user);

    /// <summary>
    /// Unidade A: aprovado com um aparelho, aprovado com dois, sem aprovação (com aparelho) e aprovado sem aparelho.
    /// Unidade B: aprovado com um aparelho. Unidade C: ninguém que receba.
    /// </summary>
    private async Task<(Guid A, Guid B, Guid C)> SeedAsync()
    {
        await using var db = NewContext(new FakeUser(RoleNames.Master, null));
        await db.Database.MigrateAsync(Ct);
        var (a, b, c) = (new Unit("Unidade A Sintética"), new Unit("Unidade B Sintética"), new Unit("Unidade C Sintética"));
        db.AddRange(a, b, c);
        void Add(Unit at, bool approved, int tokens)
        {
            var user = new AppUser { UserName = $"aluno-{Guid.NewGuid():N}", UnitId = at.Id };
            db.Add(user); // o Identity gera o id ao rastrear
            var student = new Student(user.Id, at.Id, $"P-{Guid.NewGuid():N}"[..8], "Aluno Fictício", "Rua Sintética, 1",
                new DateOnly(2016, 1, 1), "Responsável Fictício", "5A", new DateOnly(2026, 12, 1));
            if (approved)
            {
                student.ApproveByGuardian();
            }

            db.Add(student);
            db.PushTokens.AddRange(Enumerable.Range(0, tokens)
                .Select(_ => new PushToken(user.Id, $"token-sintetico-{Guid.NewGuid():N}", "android", DateTimeOffset.UtcNow)));
        }

        Add(a, approved: true, tokens: 1);
        Add(a, approved: true, tokens: 2);
        Add(a, approved: false, tokens: 1);
        Add(a, approved: true, tokens: 0);
        Add(b, approved: true, tokens: 1);
        Add(c, approved: false, tokens: 1);
        await db.SaveChangesAsync(Ct);
        return (a.Id, b.Id, c.Id);
    }

    private async Task<NoticeAudience> CountAsync(FakeUser user)
    {
        await using var db = NewContext(user);
        return await NoticeAudience.CountAsync(db, Ct);
    }

    [Fact]
    public async Task Master_ve_o_total_e_cada_unidade_so_com_aprovados_com_aparelho_contados_uma_vez()
    {
        var (a, b, c) = await SeedAsync();

        var audience = await CountAsync(new FakeUser(RoleNames.Master, null));

        Assert.Equal(3, audience.All);
        Assert.Equal(2, audience.ByUnit[a]); // sem aprovação e sem aparelho não contam; dois aparelhos contam uma vez
        Assert.Equal(1, audience.ByUnit[b]);
        Assert.False(audience.ByUnit.ContainsKey(c));
    }

    [Fact]
    public async Task Administrador_conta_so_a_propria_unidade()
    {
        var (a, b, _) = await SeedAsync();

        var audience = await CountAsync(new FakeUser(RoleNames.Admin, b));

        Assert.Equal(1, audience.All);
        Assert.Equal([b], audience.ByUnit.Keys);
        Assert.False(audience.ByUnit.ContainsKey(a));
    }

    private sealed class FakeUser(string role, Guid? unitId) : ICurrentUser
    {
        public bool IsAuthenticated => true;

        public Guid? UserId { get; } = Guid.NewGuid();

        public Guid? UnitId => unitId;

        public bool IsInRole(string r) => r == role;
    }
}
