using Helinho.Application.Push;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Helinho.IntegrationTests;

/// <summary>Issue #455: limpeza diária do push (ADR-0010 §8.4). Sem host web; contexto sem usuário, como no trabalhador.</summary>
[Collection(PostgresCollection.Name)]
public class PushRetentionTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
    private readonly string _database = $"pushret_{Guid.NewGuid():N}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private AppDbContext NewContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = _database }.ConnectionString)
            .Options, new FakeUser("", null)); // sem papel nem unidade: o filtro global esconderia os avisos

    [Fact]
    public async Task Apaga_token_parado_ha_90_dias_notificacao_de_30_dias_e_texto_de_aviso_enviado_ou_cancelado_ha_30_dias()
    {
        await using var db = NewContext();
        await db.Database.MigrateAsync(Ct);
        var unit = new Unit("Unidade Sintética");
        var user = new AppUser { UserName = $"aluno-{Guid.NewGuid():N}", UnitId = unit.Id };
        db.AddRange(unit, user);
        var student = new Student(user.Id, unit.Id, "P-RET01", "Aluno Fictício", "Rua Sintética, 1",
            new DateOnly(2016, 1, 1), "Responsável Fictício", "5A", new DateOnly(2026, 1, 1));
        db.Add(student);
        PushToken Token(int days) => new(user.Id, $"token-sintetico-{Guid.NewGuid():N}", "android", Now.AddDays(-days));
        var (idle, renewed) = (Token(91), Token(89));
        db.PushTokens.AddRange(idle, renewed);
        PushNotification Notification(int days) => new(student.Id, PushTrigger.Notice, $"notice:{Guid.NewGuid()}", new DateOnly(2026, 1, 1), Now.AddDays(-days));
        var (oldNotification, recentNotification) = (Notification(31), Notification(29));
        db.PushNotifications.AddRange(oldNotification, recentNotification);
        PushNotice Notice(int days) => new(user.Id, unit.Id, "Recado sintético.", Now.AddDays(-days - 1), Now.AddDays(-days));
        var (sentOld, sentRecent, cancelledOld, pending) = (Notice(31), Notice(29), Notice(31), Notice(40));
        sentOld.MarkSent(Now.AddDays(-31), 1);
        sentRecent.MarkSent(Now.AddDays(-29), 1);
        db.PushNotices.AddRange(sentOld, sentRecent, cancelledOld, pending);
        db.Entry(cancelledOld).Property(n => n.CancelledAt).CurrentValue = Now.AddDays(-31); // o cancelamento entra na fatia da tela
        await db.SaveChangesAsync(Ct);

        var first = await PushRetention.PurgeAsync(db, Now, Ct);
        var second = await PushRetention.PurgeAsync(db, Now, Ct); // idempotente
        await using var read = NewContext();

        Assert.Equal(new PushRetentionResult(1, 1, 2), first);
        Assert.Equal(new PushRetentionResult(0, 0, 0), second);
        Assert.Equal([renewed.Id], await read.PushTokens.Select(t => t.Id).ToListAsync(Ct));
        Assert.Equal([recentNotification.Id], await read.PushNotifications.Select(n => n.Id).ToListAsync(Ct));
        // ignora-filtro: a conferência do teste roda sem usuário de painel, como o trabalhador.
        var notices = await read.PushNotices.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(n => n.Id, Ct);
        Assert.Equal((null, Now.AddDays(-31), 1), (notices[sentOld.Id].Body, notices[sentOld.Id].SentAt, notices[sentOld.Id].RecipientCount));
        Assert.Null(notices[cancelledOld.Id].Body);
        Assert.Equal("Recado sintético.", notices[sentRecent.Id].Body);
        Assert.Equal("Recado sintético.", notices[pending.Id].Body); // nem enviado nem cancelado: o texto ainda vai sair
    }
}
