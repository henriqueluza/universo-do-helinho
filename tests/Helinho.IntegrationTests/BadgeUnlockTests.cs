using System.Net.Http.Json;
using System.Text.Json;
using Helinho.Application.Push;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Helinho.Infrastructure.Seeding;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Helinho.IntegrationTests;

/// <summary>Seis conquistas oficiais (P22): regras de desbloqueio na gravação do POST /quiz/{id}/answer, com o limite de cada uma.</summary>
[Collection(PostgresCollection.Name)]
public class BadgeUnlockTests(PostgresFixture postgres)
{
    private static readonly DateOnly Birth = new(2014, 1, 1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(8, true, false)]
    [InlineData(9, true, true)]
    [InlineData(9, false, false)]
    public async Task Amigo_da_natureza_com_dez_acertos_em_ambiental(int prior, bool correct, bool unlocked)
    {
        await using var game = await StartAsync(QuizType.Ambiental);
        await game.PriorAsync(QuizType.Ambiental, prior, correct: true);

        await game.AnswerAsync("ambiental", correct ? "b" : "a");

        Assert.Equal(unlocked, (await game.CodesAsync()).Contains(BadgeCatalog.AmigoDaNatureza));
    }

    [Fact]
    public async Task Amigo_da_natureza_ignora_acertos_de_outro_tipo()
    {
        await using var game = await StartAsync(QuizType.Ambiental);
        await game.PriorAsync(QuizType.Esportivo, 9, correct: true);

        await game.AnswerAsync("ambiental", "b");

        Assert.DoesNotContain(BadgeCatalog.AmigoDaNatureza, await game.CodesAsync());
    }

    [Theory]
    [InlineData(98, "b", false)]
    [InlineData(99, "b", true)]
    [InlineData(99, "a", true)] // errar também é responder
    [InlineData(99, "", false)] // tempo esgotado não é resposta com alternativa
    public async Task Cem_perguntas_conta_respostas_com_alternativa(int prior, string option, bool unlocked)
    {
        await using var game = await StartAsync(QuizType.Esportivo);
        await game.PriorAsync(QuizType.Esportivo, prior, correct: true);

        await game.AnswerAsync("esportivo", option);

        Assert.Equal(unlocked, (await game.CodesAsync()).Contains(BadgeCatalog.CemPerguntas));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(32, false)] // uma das respostas é do mês anterior em Brasília
    public async Task Curioso_do_mes_pede_os_cinco_tipos_no_mesmo_mes(int daysAgoOfOneType, bool unlocked)
    {
        await using var game = await StartAsync(QuizType.Cultural);
        var ago = TimeSpan.FromDays(daysAgoOfOneType);
        await game.PriorAsync(QuizType.Ambiental, 1, correct: true);
        await game.PriorAsync(QuizType.Conhecimento, 1, correct: true);
        await game.PriorAsync(QuizType.Esportivo, 1, correct: true, ago: ago == TimeSpan.Zero ? null : ago);
        await game.PriorAsync(QuizType.Diversidade, 1, correct: true);

        await game.AnswerAsync("cultural", "b");

        Assert.Equal(unlocked, (await game.CodesAsync()).Contains(BadgeCatalog.CurioDoMes));
    }

    [Fact]
    public async Task Curioso_do_mes_nao_desbloqueia_com_so_quatro_tipos_contando_a_resposta_atual()
    {
        await using var game = await StartAsync(QuizType.Cultural);
        await game.PriorAsync(QuizType.Ambiental, 1, correct: true);
        await game.PriorAsync(QuizType.Conhecimento, 1, correct: true);
        await game.PriorAsync(QuizType.Esportivo, 1, correct: true);

        await game.AnswerAsync("cultural", "b");

        Assert.DoesNotContain(BadgeCatalog.CurioDoMes, await game.CodesAsync());
    }

    [Fact]
    public async Task Leitor_da_lia_desbloqueia_quando_a_ultima_pergunta_da_sessao_de_diversidade_esgota_o_tempo()
    {
        await using var game = await StartAsync(QuizType.Diversidade, questions: 2);

        await game.AnswerAsync("diversidade", "b");
        var last = await game.AnswerAsync("diversidade", ""); // tempo esgotado

        Assert.False(last.GetProperty("has_next").GetBoolean());
        Assert.Contains(BadgeCatalog.LeitorDaLia, await game.CodesAsync());
    }

    [Fact]
    public async Task Limpeza_do_seed_remove_selo_fora_do_catalogo_e_as_conquistas_ligadas_e_preserva_os_oficiais()
    {
        await using var game = await StartAsync(QuizType.Cultural);
        await game.AnswerAsync("cultural", "b"); // desbloqueia visitou-o-atelie (oficial)
        var stray = await game.AddStrayBadgeAsync();

        await game.CleanupAsync();

        Assert.False(await game.BadgeExistsAsync(stray));
        Assert.False(await game.StudentBadgeExistsAsync(stray));
        Assert.Equal([BadgeCatalog.VisitouOAtelie], await game.CodesAsync());
        Assert.Equal(BadgeCatalog.All.Count, await game.BadgeCountAsync());
    }

    [Fact]
    public async Task Leitor_da_lia_so_ao_concluir_a_sessao_de_diversidade()
    {
        await using var game = await StartAsync(QuizType.Diversidade, questions: 3);

        var first = await game.AnswerAsync("diversidade", "b");
        Assert.True(first.GetProperty("has_next").GetBoolean());
        Assert.DoesNotContain(BadgeCatalog.LeitorDaLia, await game.CodesAsync());

        JsonElement last;
        do
        {
            last = await game.AnswerAsync("diversidade", "b");
        }
        while (last.GetProperty("has_next").GetBoolean());

        Assert.Contains(BadgeCatalog.LeitorDaLia, await game.CodesAsync());
    }

    [Fact]
    public async Task Sessao_concluida_de_outro_tipo_nao_da_o_leitor_da_lia()
    {
        await using var game = await StartAsync(QuizType.Ambiental, questions: 1);

        await game.AnswerAsync("ambiental", "b");

        Assert.DoesNotContain(BadgeCatalog.LeitorDaLia, await game.CodesAsync());
    }

    [Theory]
    [InlineData(4480, "b", false)] // 4490 XP
    [InlineData(4490, "b", true)] // 4500 XP = nível 10
    [InlineData(4490, "a", false)] // erro não dá XP
    public async Task Nivel_10_ao_alcancar_4500_xp(int xpBefore, string option, bool unlocked)
    {
        await using var game = await StartAsync(QuizType.Conhecimento);
        await game.SetXpAsync(xpBefore);

        await game.AnswerAsync("conhecimento", option);

        Assert.Equal(unlocked, (await game.CodesAsync()).Contains(BadgeCatalog.Nivel10));
    }

    [Theory]
    [InlineData("b")]
    [InlineData("a")]
    public async Task Visitou_o_atelie_na_primeira_resposta_em_cultural(string option)
    {
        await using var game = await StartAsync(QuizType.Cultural);

        await game.AnswerAsync("cultural", option);

        Assert.Equal([BadgeCatalog.VisitouOAtelie], await game.CodesAsync());
    }

    [Fact]
    public async Task Tempo_esgotado_em_cultural_nao_desbloqueia_nada()
    {
        await using var game = await StartAsync(QuizType.Cultural);

        await game.AnswerAsync("cultural", "");

        Assert.Empty(await game.CodesAsync());
    }

    [Fact]
    public async Task Nao_desbloqueia_duas_vezes_e_a_lista_traz_as_seis_com_unlocked()
    {
        await using var game = await StartAsync(QuizType.Cultural);

        await game.AnswerAsync("cultural", "b");
        await game.AnswerAsync("cultural", "b");

        Assert.Equal([BadgeCatalog.VisitouOAtelie], await game.CodesAsync());
        var list = await game.Client.GetFromJsonAsync<JsonElement>("/api/user/badges", Ct);
        Assert.Equal(1, list.GetProperty("total_pages").GetInt32());
        var items = list.GetProperty("badges").EnumerateArray().ToList();
        Assert.Equal(BadgeCatalog.All.Select(b => b.Code).Order(), items.Select(i => i.GetProperty("id").GetString()!));
        Assert.Equal(
            [BadgeCatalog.VisitouOAtelie],
            items.Where(i => i.GetProperty("unlocked").GetBoolean()).Select(i => i.GetProperty("id").GetString()));
        Assert.All(items, i => Assert.Equal(i.GetProperty("id").GetString(), i.GetProperty("visual").GetString()));
    }

    [Fact]
    public async Task Conquista_fora_da_janela_do_push_nao_quebra_a_resposta_e_nao_enfileira()
    {
        // 20h de Brasília: push ligado (Fake), mas a conquista fora da janela é descartada (ADR-0010 §6) e a validade já passou.
        var night = PushRules.At(PushRules.LocalDay(DateTimeOffset.UtcNow), TimeSpan.FromHours(20));
        await using var game = await StartAsync(QuizType.Cultural, clock: new FixedClock(night));

        await game.AnswerAsync("cultural", "b"); // falha se a resposta não for 2xx

        Assert.Equal([BadgeCatalog.VisitouOAtelie], await game.CodesAsync());
        Assert.False(await game.HasFanoutAsync());
    }

    private async Task<Game> StartAsync(QuizType type, int questions = 4, FixedClock? clock = null)
    {
        var factory = new HelinhoWebFactory(postgres, clock: clock);
        var web = factory.WithTestSessions();
        await using var scope = web.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync(Ct);
        await BadgeCatalogSeeder.EnsureAsync(db, Ct);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var unit = new Unit($"Unidade {suffix}");
        var user = new AppUser { UserName = $"aluno{suffix}", UnitId = unit.Id };
        db.Users.Add(user);
        db.Units.Add(unit);
        var student = new Student(
            user.Id, unit.Id, $"P-{suffix}", "Aluno Fictício", "Rua Sintética, 1",
            Birth, "Responsável Fictício", "5A", new DateOnly(2026, 11, 10));
        db.Students.Add(student);
        var band = AgeBands.FromBirthDate(Birth, DateOnly.FromDateTime(DateTime.UtcNow));
        var pool = new Dictionary<QuizType, Question>();
        foreach (var t in Enum.GetValues<QuizType>())
        {
            for (var i = 0; i < (t == type ? questions : 1); i++)
            {
                var q = new Question(t, band, $"{t} {i}", "Explicação.", [("A", false), ("B", true), ("C", false), ("D", false)]);
                q.Approve();
                db.Questions.Add(q);
                pool.TryAdd(t, q);
            }
        }

        await db.SaveChangesAsync(Ct);
        return new Game(factory, web, student.Id, pool.ToDictionary(p => p.Key, p => p.Value.Id));
    }

    private sealed class Game(HelinhoWebFactory factory, WebApplicationFactory<Program> web, Guid studentId, Dictionary<QuizType, Guid> pool)
        : IAsyncDisposable
    {
        public HttpClient Client { get; } = web.CreateStudentClient(studentId);

        /// <summary>Respostas anteriores, cada uma em sessão concluída própria (com alternativa, no instante dado).</summary>
        public async Task PriorAsync(QuizType type, int count, bool correct, TimeSpan? ago = null)
        {
            await using var scope = web.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var at = DateTimeOffset.UtcNow - (ago ?? TimeSpan.FromMinutes(1));
            for (var i = 0; i < count; i++)
            {
                var session = new QuizSession(studentId, type, 1, at);
                session.Complete(at);
                db.QuizSessions.Add(session);
                db.QuizAnswers.Add(new QuizAnswer(session.Id, pool[type], correct ? "b" : "a", correct, 0, at));
            }

            await db.SaveChangesAsync(Ct);
        }

        public async Task<Guid> AddStrayBadgeAsync()
        {
            await using var scope = web.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var badge = new Badge("selo-fora-do-catalogo", "Selo antigo", "x");
            db.Badges.Add(badge);
            db.StudentBadges.Add(new StudentBadge(studentId, badge.Id, DateTimeOffset.UtcNow));
            await db.SaveChangesAsync(Ct);
            return badge.Id;
        }

        public async Task CleanupAsync()
        {
            await using var scope = web.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await BadgeCatalogSeeder.RemoveOutsideCatalogAsync(db, Ct);
        }

        public async Task<bool> BadgeExistsAsync(Guid id)
        {
            await using var scope = web.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Badges.AnyAsync(b => b.Id == id, Ct);
        }

        public async Task<bool> StudentBadgeExistsAsync(Guid badgeId)
        {
            await using var scope = web.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AppDbContext>().StudentBadges.AnyAsync(sb => sb.BadgeId == badgeId, Ct);
        }

        public async Task<int> BadgeCountAsync()
        {
            await using var scope = web.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Badges.CountAsync(Ct);
        }

        public async Task SetXpAsync(int xp)
        {
            await using var scope = web.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Students.IgnoreQueryFilters().Where(s => s.Id == studentId)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.Xp, xp), Ct);
        }

        /// <summary>Responde a pergunta corrente; <c>""</c> é tempo esgotado.</summary>
        public async Task<JsonElement> AnswerAsync(string type, string option)
        {
            var random = await Client.GetFromJsonAsync<JsonElement>($"/api/quiz/random?quiz_type={type}", Ct);
            var id = random.GetProperty("question_id").GetString();
            var response = await Client.PostAsJsonAsync($"/api/quiz/{id}/answer", new { option_id = option }, Ct);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
            return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        }

        public async Task<bool> HasFanoutAsync()
        {
            await using var scope = web.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AppDbContext>().QueueJobs
                .AnyAsync(j => j.Type == PushRules.FanoutJobType && j.SubjectId == studentId, Ct);
        }

        public async Task<List<string>> CodesAsync()
        {
            await using var scope = web.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            return await db.StudentBadges.Where(sb => sb.StudentId == studentId)
                .Join(db.Badges, sb => sb.BadgeId, b => b.Id, (sb, b) => b.Code).OrderBy(c => c).ToListAsync(Ct);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await factory.DisposeAsync();
        }
    }
}
