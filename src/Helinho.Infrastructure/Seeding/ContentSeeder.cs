using Helinho.Application.Abstractions;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Infrastructure.Seeding;

/// <summary>
/// Seed sintético de conteúdo: questões (<see cref="QuestionBank"/>), 1 evento ativo e 1 encerrado, 3 missões diárias e 10 conquistas.
/// Idempotente (chave natural por item) e com datas relativas ao dia da execução (<see cref="IClock"/>).
/// O bônus diário não tem entidade (contrato congelado) e não é semeado: a Issue #30 define seus valores.
/// </summary>
public sealed class ContentSeeder(AppDbContext db, IClock clock) : ISeeder
{
    public const string ActiveEventTitle = "Semana da Floresta (fictícia)";
    public const string EndedEventTitle = "Copa da Escola (fictícia)";

    public static readonly IReadOnlyList<(string Code, string Title)> Badges =
    [
        ("primeiro-passo", "Primeiro Passo"), ("curioso", "Curioso"), ("guardiao-vila", "Guardião da Vila"),
        ("craque", "Craque da Turma"), ("artista", "Pequeno Artista"), ("amigo-de-todos", "Amigo de Todos"),
        ("sequencia-3", "Três Dias Seguidos"), ("sequencia-7", "Semana Completa"),
        ("explorador", "Explorador de Quizzes"), ("mestre-do-saber", "Mestre do Saber"),
    ];

    public int Order => 20;

    public async Task SeedAsync(CancellationToken cancellationToken)
    {
        await SeedQuestionsAsync(cancellationToken);
        await SeedEventsAsync(cancellationToken);
        await SeedQuestsAsync(cancellationToken);
        await SeedBadgesAsync(cancellationToken);
        await SeedCuriositiesAsync(cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task SeedQuestionsAsync(CancellationToken ct)
    {
        var existing = (await db.Questions.Select(q => q.Statement).ToListAsync(ct)).ToHashSet();
        var index = 0;
        foreach (var item in QuestionBank.All)
        {
            var position = index++ % 4; // a alternativa correta varia entre a, b, c e d
            if (existing.Contains(item.Statement))
            {
                continue;
            }

            var options = item.Wrong.Select(w => (w, false)).ToList();
            options.Insert(position, (item.Correct, true));
            var question = new Question(item.Type, item.Band, item.Statement, item.Explanation, options);
            if (item.Approved)
            {
                question.Approve();
            }

            db.Questions.Add(question);
        }
    }

    private async Task SeedEventsAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        if (!await db.LiveEvents.AnyAsync(e => e.Title == ActiveEventTitle, ct))
        {
            db.LiveEvents.Add(new LiveEvent(ActiveEventTitle, "Quizzes ambientais valem mais esta semana", QuizType.Ambiental, now.AddDays(5)));
        }

        if (!await db.LiveEvents.AnyAsync(e => e.Title == EndedEventTitle, ct))
        {
            db.LiveEvents.Add(new LiveEvent(EndedEventTitle, "Campeonato de quizzes esportivos", QuizType.Esportivo, now.AddDays(-10)));
        }
    }

    private async Task SeedQuestsAsync(CancellationToken ct)
    {
        (string Title, int Target, int Xp, QuizType? Type, QuestKind Kind)[] quests =
        [
            ("Responda 3 perguntas ambientais (fictícia)", 3, 30, QuizType.Ambiental, QuestKind.Answer),
            ("Acerte 3 perguntas hoje (fictícia)", 3, 30, null, QuestKind.Correct),
            ("Acerte 3 seguidas (fictícia)", 3, 50, null, QuestKind.Streak),
        ];
        var titles = (await db.DailyQuests.Select(q => q.Title).ToListAsync(ct)).ToHashSet();
        foreach (var (title, target, xp, type, kind) in quests.Where(q => !titles.Contains(q.Title)))
        {
            if (titles.Count >= DailyQuest.MaxCount)
            {
                break; // P21: nunca mais de três missões (banco antigo ou editado no painel).
            }

            titles.Add(title);
            db.DailyQuests.Add(new DailyQuest(title, target, xp, type, kind));
        }
    }

    private async Task SeedBadgesAsync(CancellationToken ct)
    {
        var codes = (await db.Badges.Select(b => b.Code).ToListAsync(ct)).ToHashSet();
        foreach (var (code, title) in Badges.Where(b => !codes.Contains(b.Code)))
        {
            db.Badges.Add(new Badge(code, title, $"badge-{code}"));
        }
    }

    private async Task SeedCuriositiesAsync(CancellationToken ct)
    {
        (string Code, QuizType Type, string Text)[] items =
        [
            ("cur-amb-001", QuizType.Ambiental, "Uma árvore adulta solta, em um dia, oxigênio suficiente para duas pessoas respirarem (fictícia)."),
            ("cur-amb-002", QuizType.Ambiental, "Separar o lixo ajuda o papel e o vidro a virarem coisas novas (fictícia)."),
            ("cur-con-001", QuizType.Conhecimento, "A primeira pessoa a escrever um programa de computador foi Ada Lovelace (fictícia)."),
            ("cur-con-002", QuizType.Conhecimento, "O Sol é uma estrela, e a luz dele leva cerca de oito minutos para chegar até nós (fictícia)."),
            ("cur-esp-001", QuizType.Esportivo, "No basquete em cadeira de rodas, a quadra e a altura da cesta são as mesmas do basquete comum (fictícia)."),
            ("cur-esp-002", QuizType.Esportivo, "Alongar antes de brincar ajuda o corpo a se preparar para o movimento (fictícia)."),
            ("cur-cul-001", QuizType.Cultural, "A capoeira mistura dança, luta e música, e nasceu da cultura afro-brasileira (fictícia)."),
            ("cur-cul-002", QuizType.Cultural, "O frevo é uma dança de Pernambuco feita com sombrinhas coloridas (fictícia)."),
            ("cur-div-001", QuizType.Diversidade, "A Libras é uma língua de verdade, com gramática própria, usada por pessoas surdas (fictícia)."),
            ("cur-div-002", QuizType.Diversidade, "Cada pessoa aprende de um jeito, e respeitar o ritmo do colega faz a turma crescer junta (fictícia)."),
        ];
        var codes = (await db.Curiosities.Select(c => c.Code).ToListAsync(ct)).ToHashSet();
        foreach (var (code, type, text) in items.Where(i => !codes.Contains(i.Code)))
        {
            db.Curiosities.Add(new Curiosity(code, type, text, true));
        }
    }
}
