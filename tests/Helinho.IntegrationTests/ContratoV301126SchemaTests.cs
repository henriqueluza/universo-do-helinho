using Helinho.Domain.Entities;
using Helinho.Infrastructure.Fakes;
using Helinho.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Helinho.IntegrationTests;

/// <summary>Issue #363: a migração única do contrato de 30/11/2026 (ADR-0006). Sem host web: só o contexto e o banco.</summary>
[Collection(PostgresCollection.Name)]
public class ContratoV301126SchemaTests(PostgresFixture postgres)
{
    private readonly string _database = $"v301126_{Guid.NewGuid():N}"; // um banco por teste

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private AppDbContext NewContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = _database }.ConnectionString)
            .Options, new AnonymousCurrentUser());

    private static Task<List<string>> QueryAsync(AppDbContext db, FormattableString sql) => db.Database.SqlQuery<string>(sql).ToListAsync(Ct);

    [Fact]
    public async Task Migracao_cria_slot_opcao_nula_e_tabela_de_curiosidades()
    {
        await using var db = NewContext();
        await db.Database.MigrateAsync(Ct);

        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Equal(
            ["InventoryItems.Slot NO ''::character varying", "QuizAnswers.OptionKey YES "],
            await QueryAsync(db, $"""
                SELECT table_name || '.' || column_name || ' ' || is_nullable || ' ' || COALESCE(column_default, '') AS "Value"
                  FROM information_schema.columns
                 WHERE (table_name, column_name) IN (('InventoryItems', 'Slot'), ('QuizAnswers', 'OptionKey'))
                 ORDER BY table_name
                """));
        Assert.Equal(
            ["Id uuid NO", "Code character varying NO", "QuizType character varying NO", "Text character varying NO", "IsActive boolean NO"],
            await QueryAsync(db, $"""
                SELECT column_name || ' ' || data_type || ' ' || is_nullable AS "Value"
                  FROM information_schema.columns WHERE table_name = 'Curiosities' ORDER BY ordinal_position
                """));
        var indexes = await QueryAsync(db, $"""
            SELECT indexdef AS "Value" FROM pg_indexes WHERE tablename IN ('InventoryItems', 'Curiosities') AND indexname <> 'PK_' || tablename
            """);
        Assert.Contains(indexes, i => i.StartsWith("CREATE UNIQUE INDEX \"IX_InventoryItems_StudentId_Slot\"", StringComparison.Ordinal)
            && i.EndsWith("(\"StudentId\", \"Slot\") WHERE ((\"Slot\")::text <> ''::text)", StringComparison.Ordinal));
        Assert.Contains(indexes, i => i.StartsWith("CREATE UNIQUE INDEX \"IX_Curiosities_Code\"", StringComparison.Ordinal));
        Assert.DoesNotContain(indexes, i => i.Contains("\"Type\"", StringComparison.Ordinal)); // mais de um item por type
    }

    [Fact]
    public async Task Item_gravado_antes_da_migracao_fica_com_slot_vazio_e_nao_entra_no_indice()
    {
        await using var db = NewContext();
        var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
        await migrator.MigrateAsync("AddAiQuestionDrafts", Ct);
        var studentId = await SeedStudentAsync(db);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "InventoryItems" ("Id", "StudentId", "ItemId", "Name", "Type") VALUES
              ({Guid.NewGuid()}, {studentId}, 'cabelo-02', 'Cacheado', 'cabelo'),
              ({Guid.NewGuid()}, {studentId}, 'acess-02', 'Boné', 'acessorio')
            """, Ct);

        await migrator.MigrateAsync(cancellationToken: Ct);

        Assert.Equal(["", ""], await db.InventoryItems.Select(i => i.Slot).ToListAsync(Ct));
        // Aprovado antes do registro (#425): quem e quando ficam nulos.
        Assert.Equal<(bool, Guid?, DateTimeOffset?)>((true, null, null), await db.Students.IgnoreQueryFilters().Where(s => s.Id == studentId)
            .Select(s => new ValueTuple<bool, Guid?, DateTimeOffset?>(s.GuardianApproved, s.GuardianApprovedBy, s.GuardianApprovedAt)).SingleAsync(Ct));
        db.InventoryItems.AddRange(
            new InventoryItem(studentId, "acess-03", "Óculos redondos", "acessorio", "olhos"),
            new InventoryItem(studentId, "acess-04", "Cordão", "acessorio", "pescoco"));
        await db.SaveChangesAsync(Ct); // vários acessorio, em slots diferentes
        db.InventoryItems.Add(new InventoryItem(studentId, "acess-05", "Óculos escuros", "acessorio", "olhos"));
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, (error.InnerException as PostgresException)?.SqlState);
    }

    private static async Task<Guid> SeedStudentAsync(AppDbContext db)
    {
        var unit = new Unit("Unidade Sintética");
        var user = new AppUser { UserName = "aluno-sintetico", UnitId = unit.Id };
        db.AddRange(unit, user); // o Add gera o Id do usuário
        await db.SaveChangesAsync(Ct);
        // SQL com as colunas da época: o modelo atual tem colunas de migrações posteriores (#425). Aluno já aprovado.
        var studentId = Guid.NewGuid();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "Students" ("Id", "UserId", "UnitId", "Enrollment", "FullName", "Rg", "Cpf", "Address", "BirthDate",
              "GuardianName", "ClassName", "GuardianApproved", "Avatar", "Xp")
            VALUES ({studentId}, {user.Id}, {unit.Id}, 'P-0001', 'Aluno Fictício', '00.000.000-0', '000.000.000-00', 'Rua Sintética, 1',
              {new DateOnly(2016, 1, 1)}, 'Responsável Fictício', '5A', TRUE, '', 0)
            """, Ct);
        return studentId;
    }

    [Fact]
    public async Task Migracao_do_tipo_de_missao_cria_coluna_nao_nula_com_padrao_answer()
    {
        await using var db = NewContext();
        await db.Database.MigrateAsync(Ct);

        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Equal(
            ["DailyQuests.Kind NO 'answer'::character varying"],
            await QueryAsync(db, $"""
                SELECT table_name || '.' || column_name || ' ' || is_nullable || ' ' || COALESCE(column_default, '') AS "Value"
                  FROM information_schema.columns
                 WHERE table_name = 'DailyQuests' AND column_name = 'Kind'
                """));
    }
}
