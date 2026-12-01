using Helinho.Application.Abstractions;
using Helinho.Application.LiveEvents;
using Helinho.Domain.Entities;

namespace Helinho.Application.Painel;

/// <summary>
/// Período do Painel Recreio: os N dias civis de Brasília que terminam hoje (N já normalizado por
/// <see cref="GetDashboard.NormalizeDays"/>) e o período anterior, os N dias imediatamente antes. Cada dia vai de 00:00
/// (inclusive) a 00:00 do dia seguinte (exclusive), em <c>America/Sao_Paulo</c>. <c>End</c> é o início de amanhã.
/// </summary>
public sealed record DashboardPeriod(
    int Days, DateOnly Today, DateOnly From, DateOnly PreviousFrom,
    DateTimeOffset Start, DateTimeOffset PreviousStart, DateTimeOffset End)
{
    public static DashboardPeriod Of(DateTimeOffset now, int days)
    {
        var normalized = GetDashboard.NormalizeDays(days);
        var today = DateOnly.FromDateTime(BrasiliaTime.ToLocal(now));
        var from = today.AddDays(1 - normalized);
        var previousFrom = from.AddDays(-normalized);
        return new(normalized, today, from, previousFrom, StartOf(from), StartOf(previousFrom), StartOf(today.AddDays(1)));
    }

    /// <summary>00:00 de Brasília do dia, como instante UTC.</summary>
    public static DateTimeOffset StartOf(DateOnly day) => BrasiliaTime.ToUtc(day.ToDateTime(TimeOnly.MinValue));
}

/// <summary>Uma resposta, só com o que as regras de "jogou" precisam: quem respondeu e quando.</summary>
public sealed class StudentAnswer
{
    public Guid StudentId { get; init; }
    public DateTimeOffset AnsweredAt { get; init; }
}

/// <summary>Regras do Painel Recreio compartilhadas por mais de uma consulta. Limiares são PROPOSTA até a contratante decidir.</summary>
public static class DashboardRules
{
    /// <summary>PROPOSTA (limiar da preview): dias sem responder para o aluno contar como "sem jogar": sem resposta nos
    /// N dias civis que terminam no dia de referência. Quem nunca respondeu também conta, mesmo recém-cadastrado (o
    /// aluno não tem data de cadastro).</summary>
    public const int InactiveAfterDays = 7;

    /// <summary>PROPOSTA (a validar com a contratante): com menos respostas que isto no período, a taxa não vale (a
    /// questão não entra no ranking e o tipo não vira alerta), para uma única resposta errada não virar "0% de acerto".
    /// Um limiar só para as duas telas (separar é trivial: duas constantes).</summary>
    public const int MinAnswers = 5;

    /// <summary>Respostas dadas de <paramref name="since"/> (inclusive) a <paramref name="until"/> (exclusive): o trecho
    /// "alunos que responderam na janela", sem filtro de escopo.</summary>
    public static IQueryable<StudentAnswer> AnswersBetween(IAppDbContext db, DateTimeOffset since, DateTimeOffset until) =>
        from a in db.QuizAnswers
        where a.AnsweredAt >= since && a.AnsweredAt < until
        join qs in db.QuizSessions on a.SessionId equals qs.Id
        select new StudentAnswer { StudentId = qs.StudentId, AnsweredAt = a.AnsweredAt };
}
