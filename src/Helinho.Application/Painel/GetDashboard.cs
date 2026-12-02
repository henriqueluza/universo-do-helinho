using Helinho.Application.Abstractions;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Helinho.Application.Painel;

public sealed record DashboardQuery(AgeBand? AgeBand, int Days, Guid? UnitId);

public sealed record QuizTypeAccuracy(QuizType QuizType, int Answers, int? AccuracyPercent);

public sealed record UnitOption(Guid Id, string Name);

/// <summary>O que a tela do Painel consome deste caso de uso: as unidades do filtro (só master; vazio para os demais).</summary>
public sealed record DashboardResult(IReadOnlyList<UnitOption> Units);

/// <summary>
/// Opções e escopo do filtro do Painel. Os indicadores ficam nos casos de uso <c>GetDashboard*</c> de cada bloco; este
/// devolve só as unidades do filtro (uma consulta para master, nenhuma para os demais) e guarda as regras comuns:
/// períodos aceitos e o escopo de alunos (<see cref="ScopedStudents"/>). A faixa etária é a do aluno hoje (dia civil de Brasília).
/// </summary>
public static class GetDashboard
{
    public static readonly int[] AllowedDays = [7, 30, 90];

    public const int DefaultDays = 30;

    public static int NormalizeDays(int days) => AllowedDays.Contains(days) ? days : DefaultDays;

    public static async Task<DashboardResult> HandleAsync(IAppDbContext db, ICurrentUser user, CancellationToken cancellationToken)
    {
        var units = user.IsInRole(RoleNames.Master)
            ? await db.Units.OrderBy(u => u.Name).Select(u => new UnitOption(u.Id, u.Name)).ToListAsync(cancellationToken)
            : [];
        return new DashboardResult(units);
    }

    /// <summary>Escopo dos filtros (T1 do ADR-0001): só o master escolhe a unidade; os demais ficam presos à própria
    /// (sem unidade, não veem ninguém). O filtro global de <c>Student</c> reforça a regra.</summary>
    internal static IQueryable<Student> ScopedStudents(IAppDbContext db, ICurrentUser user, DashboardQuery query, DateOnly today)
    {
        var unitId = user.IsInRole(RoleNames.Master) ? query.UnitId : user.UnitId ?? Guid.Empty;
        var students = db.Students.AsQueryable();
        if (unitId is { } unit)
        {
            students = students.Where(s => s.UnitId == unit);
        }

        if (query.AgeBand is { } band)
        {
            var (youngest, oldest) = BirthDateRange(band, today);
            students = students.Where(s => s.BirthDate <= youngest && s.BirthDate > oldest);
        }

        return students;
    }

    /// <summary>Nascidos até <c>Youngest</c> (já têm a idade mínima) e depois de <c>Oldest</c> (ainda não passaram da máxima).</summary>
    internal static (DateOnly Youngest, DateOnly Oldest) BirthDateRange(AgeBand band, DateOnly today)
    {
        var (min, max) = band switch
        {
            AgeBand.Age6To7 => (6, 7),
            AgeBand.Age8To10 => (8, 10),
            AgeBand.Age11To12 => (11, 12),
            _ => (13, 14),
        };
        return (today.AddYears(-min), today.AddYears(-(max + 1)));
    }
}
