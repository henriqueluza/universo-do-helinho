using Helinho.Application.Push;
using Helinho.Domain;
using Helinho.Domain.Entities;

namespace Helinho.UnitTests;

/// <summary>Issue #454: regras do push (ADR-0010 §5, §6 e §8). Horários de Brasília, UTC−3.</summary>
public class PushRulesTests
{
    private static readonly DateOnly Day = new(2026, 12, 11);

    /// <summary>Dados do aluno sintético dos testes: nenhum texto do push pode trazê-los (ADR-0010 §13).</summary>
    private static readonly string[] Forbidden = ["Aluno Fictício", "Fictício", "P-0001", "aluno-sintetico", "Unidade Sintética", "Festival Sintético"];

    private static DateTimeOffset Brasilia(int hour, int minute, int day = 0) => PushRules.At(Day.AddDays(day), new TimeSpan(hour, minute, 0));

    [Theory]
    [InlineData(8, 59, false)]
    [InlineData(9, 0, true)]
    [InlineData(18, 59, true)]
    [InlineData(19, 0, false)]
    public void Janela_vai_das_9h_inclusive_as_19h_exclusive(int hour, int minute, bool inside)
    {
        Assert.Equal(inside, PushRules.IsInWindow(Brasilia(hour, minute)));
        Assert.Equal((new DateTimeOffset(2026, 12, 11, hour + 3, minute, 0, TimeSpan.Zero), TimeSpan.Zero), (Brasilia(hour, minute), Brasilia(hour, minute).Offset)); // UTC−3 fixo, devolvido em UTC
    }

    [Fact]
    public void Dia_e_o_de_Brasilia_mesmo_depois_da_meia_noite_em_UTC()
    {
        var lateNight = new DateTimeOffset(2026, 12, 12, 2, 30, 0, TimeSpan.Zero); // 23h30 do dia 11 em Brasília

        Assert.Equal(Day, PushRules.LocalDay(lateNight));
        Assert.Equal(Brasilia(9, 0, day: 1), PushRules.NextWindowStart(lateNight));
        Assert.Equal(Brasilia(9, 0), PushRules.NextWindowStart(Brasilia(8, 59)));
        Assert.Equal(Brasilia(9, 0, day: 1), PushRules.NextWindowStart(Brasilia(9, 0)));
    }

    [Fact]
    public void Adiados_saem_as_9h_com_30_segundos_entre_eles_na_ordem_de_prioridade()
    {
        PushTrigger[] byPriority = [PushTrigger.EventNew, PushTrigger.EventEnding, PushTrigger.Badge, PushTrigger.DailyQuests];

        var times = byPriority.Select(t => PushRules.DeferredUntil(t, Brasilia(20, 0))).ToList();

        Assert.Equal(byPriority.Select((_, i) => Brasilia(9, 0, day: 1).AddSeconds(30 * i)), times);
        Assert.Equal(Brasilia(9, 0, day: 1), PushRules.DeferredUntil(PushTrigger.Notice, Brasilia(20, 0)));
        Assert.Equal([false, true, true, true, true], Enum.GetValues<PushTrigger>().Reverse().Select(PushRules.CountsTowardDailyLimit));
        Assert.Equal([PushTrigger.EventNew, PushTrigger.Notice], Enum.GetValues<PushTrigger>().Where(PushRules.WaitsForWindow));
        Assert.Equal([PushTrigger.EventNew], Enum.GetValues<PushTrigger>().Where(PushRules.DefersWithoutSlot));
    }

    [Fact]
    public void Validade_da_distribuicao_segue_o_gatilho()
    {
        var now = Brasilia(17, 0);
        var endsAt = Brasilia(12, 0, day: 3);

        Assert.Equal(endsAt, PushRules.FanoutExpiresAt(PushTrigger.EventNew, now, eventEndsAt: endsAt));
        Assert.Equal(endsAt, PushRules.FanoutExpiresAt(PushTrigger.EventEnding, now, eventEndsAt: endsAt));
        Assert.Equal(Brasilia(19, 0), PushRules.FanoutExpiresAt(PushTrigger.DailyQuests, now));
        Assert.Equal(Brasilia(19, 0), PushRules.FanoutExpiresAt(PushTrigger.Badge, now));
        Assert.Equal(Brasilia(17, 5, day: 1), PushRules.FanoutExpiresAt(PushTrigger.Notice, now, noticeSendAt: Brasilia(17, 5)));
    }

    [Fact]
    public void Distribuicao_leva_so_gatilho_e_referencia_e_a_chave_da_RefKey()
    {
        var eventId = Guid.NewGuid();
        var student = Guid.NewGuid();
        var now = Brasilia(10, 0);

        var eventNew = PushRules.Fanout(PushTrigger.EventNew, eventId.ToString(), eventId, Brasilia(10, 0, day: 2), now);
        var daily = PushRules.Fanout(PushTrigger.DailyQuests, "2026-12-11", null, Brasilia(19, 0), now);
        var badge = PushRules.Fanout(PushTrigger.Badge, BadgeCatalog.Nivel10, student, Brasilia(19, 0), now);

        Assert.Equal($$"""{"v":1,"trigger":"event_new","ref":"{{eventId}}"}""", eventNew.Payload.ToJson());
        Assert.Equal(($"push.fanout:event-new:{eventId}", TimeSpan.FromDays(2)), (eventNew.IdempotencyKey, eventNew.ExpiresIn));
        Assert.Equal("""{"v":1,"trigger":"daily_quests","ref":"2026-12-11"}""", daily.Payload.ToJson());
        Assert.Equal("push.fanout:daily-quests:2026-12-11", daily.IdempotencyKey);
        Assert.Equal("""{"v":1,"trigger":"badge","ref":"nivel-10"}""", badge.Payload.ToJson());
        Assert.Equal($"push.fanout:badge:nivel-10:{student}", badge.IdempotencyKey); // a conquista de um aluno não barra a de outro
        Assert.Throws<ArgumentException>(() => PushRules.Fanout(PushTrigger.Badge, "Aluno Fictício", student, Brasilia(19, 0), now));
        Assert.All(Enum.GetValues<PushTrigger>(), t => Assert.Equal(t, PushRules.FromCode(PushRules.Code(t))));
    }

    [Fact]
    public void Conquista_fora_da_janela_ou_pedido_vencido_vira_nulo_em_vez_de_quebrar_quem_chama()
    {
        var (student, badge) = (Guid.NewGuid(), BadgeCatalog.Nivel10);
        var late = Brasilia(20, 0);

        Assert.Null(PushRules.FanoutOrNull(PushTrigger.Badge, badge, student, PushRules.FanoutExpiresAt(PushTrigger.Badge, late), late));
        Assert.Null(PushRules.FanoutOrNull(PushTrigger.Badge, badge, student, Brasilia(19, 0), Brasilia(8, 59))); // prazo ok, fora da janela
        Assert.Null(PushRules.FanoutOrNull(PushTrigger.EventNew, Guid.NewGuid().ToString(), null, Brasilia(10, 0), Brasilia(10, 0)));
        Assert.NotNull(PushRules.FanoutOrNull(PushTrigger.Badge, badge, student, Brasilia(19, 0), Brasilia(18, 59)));
        Assert.NotNull(PushRules.FanoutOrNull(PushTrigger.EventNew, Guid.NewGuid().ToString(), null, Brasilia(10, 0, day: 1), late));
        Assert.Throws<ArgumentOutOfRangeException>(() => PushRules.Fanout(PushTrigger.Badge, badge, student, Brasilia(19, 0), late));
    }

    [Fact]
    public void Entrega_e_uma_por_aparelho_e_vale_no_maximo_24_horas()
    {
        var (notification, token) = (Guid.NewGuid(), Guid.NewGuid());

        var deliver = PushRules.Deliver(notification, token, Brasilia(10, 0, day: 5), Brasilia(10, 0));
        var shortLived = PushRules.Deliver(notification, token, Brasilia(19, 0), Brasilia(17, 0));

        Assert.Equal(("push.deliver", token, $$"""{"v":1,"notificationId":"{{notification}}"}"""), (deliver.Type, deliver.SubjectId, deliver.Payload.ToJson()));
        Assert.Equal(($"push.deliver:{notification}:{token}", TimeSpan.FromHours(24)), (deliver.IdempotencyKey, deliver.ExpiresIn));
        Assert.Equal(TimeSpan.FromHours(2), shortLived.ExpiresIn);
    }

    [Fact]
    public void Todo_texto_cabe_nos_limites_e_nao_traz_dado_do_aluno()
    {
        var texts = Enum.GetValues<QuizType>().SelectMany(type => new[]
            {
                PushRules.Text(PushTrigger.EventNew, quizType: type), PushRules.Text(PushTrigger.EventEnding, quizType: type),
            })
            .Concat(BadgeCatalog.All.Select(b => PushRules.Text(PushTrigger.Badge, badgeCode: b.Code)))
            .Append(PushRules.Text(PushTrigger.DailyQuests))
            .Append(new PushText(PushRules.NoticeTitle(allUnits: true), "Recado sintético"))
            .Append(new PushText(PushRules.NoticeTitle(allUnits: false), "Recado sintético"))
            .ToList();

        Assert.Equal(5 + 5 + 6 + 1 + 2, texts.Count);
        Assert.All(texts, text =>
        {
            Assert.InRange(text.Title.Length, 1, PushRules.TitleMax);
            Assert.InRange(text.Body.Length, 1, PushRules.BodyMax);
            Assert.All(Forbidden, word => Assert.DoesNotContain(word, text.Title + " " + text.Body, StringComparison.OrdinalIgnoreCase));
        });
        Assert.Contains("Os quizzes de Diversidade valem mais", PushRules.Text(PushTrigger.EventNew, QuizType.Diversidade).Body);
        Assert.Equal("Você desbloqueou \"Nível 10\". Veja no seu perfil.", PushRules.Text(PushTrigger.Badge, badgeCode: BadgeCatalog.Nivel10).Body);
        Assert.Throws<ArgumentException>(() => PushRules.Text(PushTrigger.Badge, badgeCode: "Aluno Fictício")); // só do catálogo
    }
}
