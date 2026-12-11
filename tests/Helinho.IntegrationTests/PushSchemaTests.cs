using Helinho.Application.Abstractions;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Helinho.IntegrationTests;

/// <summary>Issue #451: a migração do push (ADR-0010 §12). Sem host web: só o contexto e o banco.</summary>
[Collection(PostgresCollection.Name)]
public class PushSchemaTests(PostgresFixture postgres)
{
    private static readonly DateOnly Day = new(2026, 12, 11);
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 15, 0, 0, TimeSpan.Zero);
    private readonly string _database = $"push_{Guid.NewGuid():N}"; // um banco por teste

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private AppDbContext NewContext(ICurrentUser? user = null) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = _database }.ConnectionString)
            .Options, user ?? new FakeUser(RoleNames.Master, null));

    private static PushNotification Sent(Guid studentId, PushTrigger trigger, string refKey) => new(studentId, trigger, refKey, Day, Now);

    private static async Task<string?> SaveErrorAsync(AppDbContext db, PushNotification notification)
    {
        db.PushNotifications.Add(notification);
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
        db.ChangeTracker.Clear();
        return (error.InnerException as PostgresException)?.ConstraintName;
    }

    [Fact]
    public async Task Indices_unicos_recusam_repeticao_e_limite_diario_mas_aceitam_dois_avisos_no_dia()
    {
        await using var db = NewContext();
        await db.Database.MigrateAsync(Ct);
        var (_, student) = await SeedStudentAsync(db);
        db.PushNotifications.AddRange(Sent(student, PushTrigger.EventNew, "event-new:1"), Sent(student, PushTrigger.Notice, "notice:1"),
            Sent(student, PushTrigger.Notice, "notice:2"));
        await db.SaveChangesAsync(Ct); // dois avisos manuais e uma automática no mesmo dia

        var nextDay = new PushNotification(student, PushTrigger.EventNew, "event-new:1", Day.AddDays(1), Now);
        Assert.Equal("IX_PushNotifications_StudentId_Trigger_RefKey", await SaveErrorAsync(db, nextDay));
        Assert.Equal("IX_PushNotifications_StudentId_LocalDay", await SaveErrorAsync(db, Sent(student, PushTrigger.Badge, "badge:primeiro-passo")));
        Assert.Equal(
            ["event_new", "notice", "notice"],
            await db.Database.SqlQuery<string>($"""SELECT "Trigger" AS "Value" FROM "PushNotifications" ORDER BY 1""").ToListAsync(Ct));
    }

    [Fact]
    public async Task Excluir_o_aluno_apaga_as_notificacoes_dele()
    {
        await using var db = NewContext();
        await db.Database.MigrateAsync(Ct);
        var (_, student) = await SeedStudentAsync(db);
        db.PushNotifications.Add(Sent(student, PushTrigger.DailyQuests, "daily-quests:2026-12-11"));
        await db.SaveChangesAsync(Ct);

        await db.Students.Where(s => s.Id == student).ExecuteDeleteAsync(Ct);

        Assert.Equal(0, await db.PushNotifications.CountAsync(Ct));
    }

    [Fact]
    public async Task Aviso_para_todas_as_unidades_so_o_master_ve()
    {
        await using var master = NewContext();
        await master.Database.MigrateAsync(Ct);
        var (unit, _) = await SeedStudentAsync(master);
        master.PushNotices.AddRange(new PushNotice(Guid.NewGuid(), null, "Recado sintético geral", Now, Now.AddMinutes(5)),
            new PushNotice(Guid.NewGuid(), unit, "Recado sintético da unidade", Now, Now.AddMinutes(5)));
        await master.SaveChangesAsync(Ct);
        await using var admin = NewContext(new FakeUser(RoleNames.Admin, unit));
        await using var adminWithoutUnit = NewContext(new FakeUser(RoleNames.Admin, null));

        Assert.Equal(2, await master.PushNotices.CountAsync(Ct));
        Assert.Equal([unit], await admin.PushNotices.Select(n => n.UnitId).ToListAsync(Ct));
        Assert.Equal(0, await adminWithoutUnit.PushNotices.CountAsync(Ct)); // nulo não casa com nulo
    }

    [Fact]
    public async Task Evento_que_ja_existia_recebe_o_instante_da_migracao_e_a_coluna_fica_sem_padrao()
    {
        await using var db = NewContext();
        var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
        await migrator.MigrateAsync("DropStudentCpfRg", Ct);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO "LiveEvents" ("Id", "Title", "Subtitle", "QuizType", "EndsAt") VALUES ({Guid.NewGuid()}, 'Festival Sintético', '', 'Cultural', {Now})
            """, Ct);
        var before = DateTimeOffset.UtcNow;

        await migrator.MigrateAsync(cancellationToken: Ct);

        var createdAt = await db.LiveEvents.Select(e => e.CreatedAt).SingleAsync(Ct);
        Assert.InRange(createdAt, before.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(5)); // relógio do contêiner pode variar
        Assert.Equal(["CreatedAt:NO:"], await db.Database.SqlQuery<string>($"""
            SELECT column_name || ':' || is_nullable || ':' || COALESCE(column_default, '') AS "Value"
              FROM information_schema.columns WHERE table_name = 'LiveEvents' AND column_name = 'CreatedAt'
            """).ToListAsync(Ct));
    }

    private static async Task<(Guid Unit, Guid Student)> SeedStudentAsync(AppDbContext db)
    {
        var unit = new Unit("Unidade Sintética");
        var user = new AppUser { UserName = "aluno-sintetico", UnitId = unit.Id };
        db.AddRange(unit, user);
        var student = new Student(user.Id, unit.Id, "P-0001", "Aluno Fictício", "Rua Sintética, 1", new DateOnly(2016, 1, 1),
            "Responsável Fictício", "5A", Day);
        db.Students.Add(student);
        await db.SaveChangesAsync(Ct);
        return (unit.Id, student.Id);
    }
}
