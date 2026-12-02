using Helinho.Application.Abstractions;
using Helinho.Application.LiveEvents;
using Helinho.Domain;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Application.Painel;

public enum FeedEventKind { QuizCompleted, BadgeUnlocked }

/// <summary>
/// Um item de "Acabou de acontecer". Privacidade (T4 do ADR-0001; os alunos são crianças): do aluno saem só o primeiro
/// nome e o nome da unidade. Nunca nome completo, matrícula, CPF, RG, endereço, responsável ou identificador.
/// <c>QuizType</c> é nulo em selo (selo não tem tipo de quiz); <c>At</c> é o instante em UTC.
/// </summary>
public sealed record FeedEvent(FeedEventKind Kind, string FirstName, string UnitName, string Text, QuizType? QuizType, DateTimeOffset At);

public sealed record DashboardFeed(IReadOnlyList<FeedEvent> Events)
{
    /// <summary>A tela mostra "Nenhuma jogada nas últimas 24 horas".</summary>
    public bool IsEmpty => Events.Count == 0;
}

/// <summary>
/// Bloco "Acabou de acontecer", só com o que tem data e hora gravadas:
/// quiz concluído ("acertou X de Y no quiz") = <c>QuizSession.CompletedAt</c>, com X e Y contados nas respostas da sessão
/// (sessão encerrada sem resposta não entra); selo ("ganhou o selo T") = <c>StudentBadge.UnlockedAt</c> + <c>Badge.Title</c>.
/// Ficam de fora por falta de dado: missão concluída e nível alcançado (sem hora gravada) e história lida (sem registro).
/// Mesmo escopo de unidade e filtro de faixa etária do <see cref="GetDashboard"/>; o período do filtro não se aplica
/// (a janela é fixa). Ordem: mais recente primeiro; no mesmo instante, quiz antes de selo e depois o identificador.
/// Duas consultas, cada uma com o limite aplicado no banco. O primeiro nome é cortado no banco: o nome completo não
/// sai do PostgreSQL (#203).
/// </summary>
public static class GetDashboardFeed
{
    /// <summary>PROPOSTA (a validar com a contratante): janela de 24 horas corridas até agora, como o estado vazio da preview.</summary>
    public const int WindowHours = 24;

    /// <summary>PROPOSTA (a validar com a contratante): cinco itens, como a preview.</summary>
    public const int Limit = 5;

    public static async Task<DashboardFeed> HandleAsync(
        IAppDbContext db, ICurrentUser user, IClock clock, DashboardQuery query, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var since = now.AddHours(-WindowHours);
        var students = from s in GetDashboard.ScopedStudents(db, user, query, DateOnly.FromDateTime(BrasiliaTime.ToLocal(now)))
                       join u in db.Units on s.UnitId equals u.Id
                       // PROPOSTA (a validar com a contratante): primeiro nome = até o primeiro separador. Os separadores são a
                       // lista Unicode White_Space (a mesma de char.IsWhiteSpace), trocada por espaço no banco: o Npgsql não traduz
                       // um laço nem Regex.Match, então a lista é explícita. O domínio só apara as pontas do nome.
                       let name = s.FullName.Replace("\t", " ").Replace("\n", " ").Replace("\u000B", " ").Replace("\u000C", " ").Replace("\r", " ").Replace("\u0085", " ").Replace("\u00A0", " ").Replace("\u1680", " ").Replace("\u2000", " ").Replace("\u2001", " ").Replace("\u2002", " ").Replace("\u2003", " ").Replace("\u2004", " ").Replace("\u2005", " ").Replace("\u2006", " ").Replace("\u2007", " ").Replace("\u2008", " ").Replace("\u2009", " ").Replace("\u200A", " ").Replace("\u2028", " ").Replace("\u2029", " ").Replace("\u202F", " ").Replace("\u205F", " ").Replace("\u3000", " ")
#pragma warning disable CA1847, CA1866 // o Npgsql não traduz as sobrecargas de char (InvalidCastException no GET do Painel)
                       let firstName = name.Contains(" ") ? name.Substring(0, name.IndexOf(" ")) : name
#pragma warning restore CA1847, CA1866
                       select new { s.Id, FirstName = firstName, UnitName = u.Name };

        var quizzes = await (from qs in db.QuizSessions
                             where qs.CompletedAt >= since && qs.CompletedAt <= now
                             join s in students on qs.StudentId equals s.Id
                             let total = db.QuizAnswers.Count(a => a.SessionId == qs.Id)
                             let correct = db.QuizAnswers.Count(a => a.SessionId == qs.Id && a.IsCorrect)
                             where total > 0
                             orderby qs.CompletedAt descending, qs.Id
                             // CompletedAt!: o filtro da janela já exclui sessão sem fim.
                             select new { qs.Id, s.FirstName, s.UnitName, qs.QuizType, At = qs.CompletedAt!.Value, Total = total, Correct = correct })
            .Take(Limit).ToListAsync(cancellationToken);
        var badges = await (from sb in db.StudentBadges
                            where sb.UnlockedAt >= since && sb.UnlockedAt <= now
                            join s in students on sb.StudentId equals s.Id
                            join b in db.Badges on sb.BadgeId equals b.Id
                            orderby sb.UnlockedAt descending, sb.Id
                            select new { sb.Id, s.FirstName, s.UnitName, b.Title, At = sb.UnlockedAt })
            .Take(Limit).ToListAsync(cancellationToken);

        var events = quizzes
            .Select(q => (q.Id, Event: new FeedEvent(
                FeedEventKind.QuizCompleted, q.FirstName, q.UnitName, $"acertou {q.Correct} de {q.Total} no quiz", q.QuizType, q.At)))
            .Concat(badges.Select(b => (b.Id, Event: new FeedEvent(
                FeedEventKind.BadgeUnlocked, b.FirstName, b.UnitName, $"ganhou o selo {b.Title}", null, b.At))))
            .OrderByDescending(e => e.Event.At).ThenBy(e => e.Event.Kind).ThenBy(e => e.Id)
            .Take(Limit).Select(e => e.Event).ToList();

        return new DashboardFeed(events);
    }
}
