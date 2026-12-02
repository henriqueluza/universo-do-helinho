using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Helinho.IntegrationTests;

/// <summary>
/// GET do Painel pelo HTTP (#203): teto de consultas SQL por papel, nenhuma consulta devolvendo o nome completo do aluno
/// e unidade forjada na query string ignorada para o administrador. Dados sintéticos.
/// </summary>
[Collection(PostgresCollection.Name)]
public class DashboardConsultasTests(PostgresFixture postgres, DashboardConsultasTests.SharedWorld shared)
    : IClassFixture<DashboardConsultasTests.SharedWorld>
{
    /// <summary>Teto medido depois da #203 (eram 21 como master e 20 como administrador). Subiu? Justifique no PR.</summary>
    private const int MasterCeiling = 18;

    private const int AdminCeiling = 17;

    private static readonly string[] Sobrenomes = ["Zelmira", "Quintanilha", "Otaviano", "Brandimarte"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal sealed record World(HelinhoWebFactory Factory, SqlRecorder Sql, Guid UnitA, Guid UnitB);

    /// <summary>Guarda o SQL e as colunas devolvidas de cada comando executado pelo host.</summary>
    internal sealed class SqlRecorder : DbCommandInterceptor
    {
        private readonly ConcurrentQueue<(string Sql, string[] Columns)> _commands = new();

        public IReadOnlyList<(string Sql, string[] Columns)> Commands => [.. _commands];

        public void Clear() => _commands.Clear();

        public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result) =>
            Record(command, result);

        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Record(command, result));

        public override object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result) =>
            Record(command, result);

        public override ValueTask<object?> ScalarExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, object? result, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Record(command, result));

        public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result) => Record(command, result);

        public override ValueTask<int> NonQueryExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Record(command, result));

        private T Record<T>(DbCommand command, T result)
        {
            var columns = result is DbDataReader reader ? Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray() : [];
            _commands.Enqueue((command.CommandText, columns));
            return result;
        }
    }

    /// <summary>Um host para a classe inteira (#215: cada host deixa observadores inotify no runner do CI).</summary>
    public sealed class SharedWorld : IAsyncDisposable
    {
        private World? _world;

        internal async Task<World> GetAsync(PostgresFixture postgres)
        {
            if (_world is null)
            {
                var sql = new SqlRecorder();
                var factory = new HelinhoWebFactory(postgres,
                    configure: services => services.ConfigureDbContext<AppDbContext>(o => o.AddInterceptors(sql)));
                try
                {
                    await factory.EnsureDatabaseAsync();
                    _world = await SeedAsync(factory, sql);
                }
                catch
                {
                    await factory.DisposeAsync();
                    throw;
                }
            }

            return _world;
        }

        public async ValueTask DisposeAsync()
        {
            if (_world is not null)
            {
                await _world.Factory.DisposeAsync();
            }
        }
    }

    // Unidade A: Ana Zelmira Quintanilha; unidade B: Caio Otaviano Brandimarte, com tab depois do primeiro nome (o corte não
    // pode depender só do espaço comum). Cada um concluiu um quiz há minutos (entra no feed).
    private static async Task<World> SeedAsync(HelinhoWebFactory factory, SqlRecorder sql)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Unit a = new("Unidade Consultas A"), b = new("Unidade Consultas B");
        db.Units.AddRange(a, b);
        var users = new[] { new AppUser { UserName = "consultas-a", UnitId = a.Id }, new AppUser { UserName = "consultas-b", UnitId = b.Id } };
        db.Users.AddRange(users);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        Student Novo(AppUser u, Unit unit, string name) => new(u.Id, unit.Id, $"CON-{name[..3]}", name, "00.000.000-0", "000.000.000-00",
            "Rua Sintética, 1", new DateOnly(2018, 3, 1), "Responsável Fictício", "5A", today);
        Student ana = Novo(users[0], a, "Ana Zelmira Quintanilha"), caio = Novo(users[1], b, "Caio\tOtaviano Brandimarte");
        db.Students.AddRange(ana, caio);
        foreach (var student in new[] { ana, caio })
        {
            var question = new Question(QuizType.Ambiental, AgeBand.Age6To7, "Pergunta sintética?", "Explicação sintética.",
                [("A", true), ("B", false), ("C", false), ("D", false)]);
            var session = new QuizSession(student.Id, QuizType.Ambiental, 10, DateTimeOffset.UtcNow.AddMinutes(-20));
            db.Questions.Add(question);
            db.QuizSessions.Add(session);
            db.QuizAnswers.Add(new QuizAnswer(session.Id, question.Id, "a", true, 0, DateTimeOffset.UtcNow.AddMinutes(-15)));
            session.Complete(DateTimeOffset.UtcNow.AddMinutes(-10));
        }

        await db.SaveChangesAsync(Ct);
        return new World(factory, sql, a.Id, b.Id);
    }

    /// <summary>GET do Painel com o SQL gravado. A primeira chamada aquece o host (chaves de proteção de dados etc.),
    /// para a contagem medir só o que a página consulta.</summary>
    private async Task<(string Html, IReadOnlyList<(string Sql, string[] Columns)> Commands)> GetAsync(string role, Func<World, Guid?> unit, string url)
    {
        var world = await shared.GetAsync(postgres);
        using var client = world.Factory.CreateClientAs(role, unit(world));
        (await client.GetAsync(url, Ct)).EnsureSuccessStatusCode();
        world.Sql.Clear();
        var response = await client.GetAsync(url, Ct);
        var commands = world.Sql.Commands;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct)), commands);
    }

    [Fact]
    public async Task GET_do_Painel_fica_no_teto_de_consultas_como_master_e_como_administrador()
    {
        var (_, master) = await GetAsync(RoleNames.Master, _ => null, "/Dashboard");
        var (_, admin) = await GetAsync(RoleNames.Admin, w => w.UnitA, "/Dashboard");

        Assert.InRange(master.Count, 1, MasterCeiling);
        Assert.InRange(admin.Count, 1, AdminCeiling);
    }

    /// <summary>T4 do ADR-0001: o feed corta o primeiro nome no banco; nenhuma consulta devolve a coluna do nome completo.</summary>
    [Fact]
    public async Task Nenhuma_consulta_do_Painel_devolve_o_nome_completo_do_aluno()
    {
        var (html, commands) = await GetAsync(RoleNames.Master, _ => null, "/Dashboard");

        Assert.All(commands, c => Assert.DoesNotContain(nameof(Student.FullName), c.Columns));
        Assert.Contains("<b>Ana</b>", html, StringComparison.Ordinal);
        Assert.Contains("<b>Caio</b>", html, StringComparison.Ordinal);
        Assert.All(Sobrenomes, sobrenome => Assert.DoesNotContain(sobrenome, html, StringComparison.Ordinal));
    }

    /// <summary>T1 do ADR-0001: administrador fica preso à própria unidade, mesmo pedindo outra na query string.</summary>
    [Fact]
    public async Task Administrador_que_forja_outra_unidade_na_query_string_continua_vendo_so_a_propria()
    {
        var world = await shared.GetAsync(postgres);
        var (html, _) = await GetAsync(RoleNames.Admin, w => w.UnitA, $"/Dashboard?unidade={world.UnitB}");

        Assert.Contains("<b>Ana</b>", html, StringComparison.Ordinal);
        Assert.Contains("Unidade Consultas A", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Caio", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Unidade Consultas B", html, StringComparison.Ordinal);
    }
}
