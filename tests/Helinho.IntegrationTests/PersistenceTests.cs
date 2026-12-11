using Helinho.Application.Abstractions;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Helinho.IntegrationTests;

[Collection(PostgresCollection.Name)]
public class PersistenceTests(PostgresFixture postgres)
{
    private static readonly DateOnly Today = new(2026, 11, 10);

    private sealed class FakeUser(string? role, Guid? unitId) : ICurrentUser
    {
        public bool IsAuthenticated => role is not null;

        public Guid? UserId => null;

        public Guid? UnitId => unitId;

        public bool IsInRole(string r) => r == role;
    }

    private AppDbContext NewContext(string database, ICurrentUser user) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(new Npgsql.NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = database }.ConnectionString)
            .Options, user);

    [Fact]
    public async Task Migracao_unica_aplica_em_banco_limpo_e_cobre_o_modelo()
    {
        await using var db = NewContext("migracao", new FakeUser(null, null));

        await db.Database.MigrateAsync(TestContext.Current.CancellationToken);

        Assert.False(db.Database.HasPendingModelChanges());
        // Exceções ao schema congelado: AddDataProtectionKeys (Issue #103, ADR-0002 §9); AddQueueJobs (Issue #223, ADR-0003 §5)
        // e AddStudentGuardianEmail (Issue #235, ADR-0003 §9), decisões D1, D5 e D15 aceitas em 22/11/2026;
        // AddAiQuestionDrafts (Issue #257, ADR-0004 §9.2): a migração única da IA, D2 e D5 aceitas em 22/11/2026;
        // ContratoV301126 (Issue #363, ADR-0006): a migração única do contrato de 30/11/2026;
        // AddDailyQuestKind (Issue #370, ADR-0007 §8): o tipo da missão diária (P21);
        // AddUniqueEmailIndex (Issue #274, ADR-0007 §4): e-mail único nas contas;
        // AddStudentGuardianApprovalRecord (Issues #374 e #425, ADR-0007): quem e quando aprovou o responsável;
        // StudentCpfRgNullable (Issue #437, ADR-0009 §1): CPF e RG anuláveis, etapa expandir;
        // DropStudentCpfRg (Issue #439, ADR-0009 §1): CPF e RG apagados, etapa contrair;
        // AddPushNotifications (Issue #451, ADR-0010 §12): a migração única do push.
        Assert.Equal(
            ["20261110034535_InitialCreate", "20261119015853_AddDataProtectionKeys", "20261122233915_AddQueueJobs",
                "20261123003244_AddStudentGuardianEmail", "20261123011145_AddAiQuestionDrafts", "20261201214153_ContratoV301126",
                "20261201230000_AddDailyQuestKind", "20261202015830_AddUniqueEmailIndex", "20261202035600_AddStudentGuardianApprovalRecord",
                "20261208031221_StudentCpfRgNullable", "20261211084112_DropStudentCpfRg",
                "20261211182448_AddPushNotifications"],
            db.Database.GetMigrations());
        // Contrair: as colunas não existem mais no banco.
        Assert.Empty(await CpfRgColumnsAsync(db, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Contrair_apaga_cpf_e_rg_e_o_down_recria_as_colunas_anulaveis_e_vazias()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = NewContext("contrair-cpf-rg", new FakeUser(null, null));
        var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
        await migrator.MigrateAsync("StudentCpfRgNullable", ct);
        Assert.Equal(["Cpf:YES", "Rg:YES"], await CpfRgColumnsAsync(db, ct));

        await migrator.MigrateAsync(cancellationToken: ct);
        Assert.Empty(await CpfRgColumnsAsync(db, ct));

        await migrator.MigrateAsync("StudentCpfRgNullable", ct);
        Assert.Equal(["Cpf:YES", "Rg:YES"], await CpfRgColumnsAsync(db, ct));
        Assert.Equal(0, await db.Database.SqlQuery<int>(
                $"SELECT COUNT(*)::int AS \"Value\" FROM \"Students\" WHERE \"Cpf\" IS NOT NULL OR \"Rg\" IS NOT NULL")
            .SingleAsync(ct));
    }

    private static Task<List<string>> CpfRgColumnsAsync(AppDbContext db, CancellationToken ct) =>
        db.Database.SqlQuery<string>(
                $"SELECT column_name || ':' || is_nullable AS \"Value\" FROM information_schema.columns WHERE table_name = 'Students' AND column_name IN ('Cpf', 'Rg') ORDER BY column_name")
            .ToListAsync(ct);

    [Fact]
    public async Task Filtro_global_isola_alunos_por_unidade()
    {
        var ct = TestContext.Current.CancellationToken;
        var unitA = new Unit("Unidade A");
        var unitB = new Unit("Unidade B");
        await using (var seed = NewContext("filtro", new FakeUser(RoleNames.Master, null)))
        {
            await seed.Database.MigrateAsync(ct);
            var users = new[] { new AppUser { UserName = "a", UnitId = unitA.Id }, new AppUser { UserName = "b", UnitId = unitB.Id } };
            seed.Users.AddRange(users);
            seed.Units.AddRange(unitA, unitB);
            seed.Students.Add(NewStudent(users[0].Id, unitA.Id, "A1"));
            seed.Students.Add(NewStudent(users[1].Id, unitB.Id, "B1"));
            await seed.SaveChangesAsync(ct);
        }

        await using var master = NewContext("filtro", new FakeUser(RoleNames.Master, null));
        await using var adminA = NewContext("filtro", new FakeUser(RoleNames.Admin, unitA.Id));
        await using var anonymous = NewContext("filtro", new FakeUser(null, null));

        Assert.Equal(2, await master.Students.CountAsync(ct));
        Assert.Equal(["A1"], await adminA.Students.Select(s => s.Enrollment).ToListAsync(ct));
        Assert.Equal(0, await anonymous.Students.CountAsync(ct));
    }

    [Fact]
    public async Task Matricula_e_unica()
    {
        var ct = TestContext.Current.CancellationToken;
        var unit = new Unit("Unidade U");
        await using var db = NewContext("unicidade", new FakeUser(RoleNames.Master, null));
        await db.Database.MigrateAsync(ct);
        var users = new[] { new AppUser { UserName = "u1", UnitId = unit.Id }, new AppUser { UserName = "u2", UnitId = unit.Id } };
        db.Users.AddRange(users);
        db.Units.Add(unit);
        db.Students.AddRange(NewStudent(users[0].Id, unit.Id, "DUP"), NewStudent(users[1].Id, unit.Id, "DUP"));

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(ct));
    }

    private static Student NewStudent(Guid userId, Guid unitId, string enrollment) =>
        new(userId, unitId, enrollment, "Aluno Fictício", "Rua Sintética, 1", new DateOnly(2016, 1, 1), "Responsável Fictício", "5A", Today);
}
