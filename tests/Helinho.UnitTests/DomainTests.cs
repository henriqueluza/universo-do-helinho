using Helinho.Domain;
using Helinho.Domain.Entities;

namespace Helinho.UnitTests;

public class DomainTests
{
    private static readonly DateOnly Today = new(2026, 11, 10);

    private static Student NewStudent(DateOnly birth, string rg = "00.000.000-0") =>
        new(Guid.NewGuid(), Guid.NewGuid(), "M001", "Aluno Fictício", rg, "000.000.000-00", "Rua Sintética, 1", birth, "Responsável Fictício", "5A", Today);

    private static (string, bool)[] Options(int correct) =>
        [("A", correct == 0), ("B", correct == 1), ("C", correct == 2), ("D", correct == 3)];

    [Theory]
    [InlineData(2020, 11, 10, AgeBand.Age6To7)]
    [InlineData(2019, 11, 11, AgeBand.Age6To7)] // ainda 6 (faz 7 amanhã)
    [InlineData(2018, 11, 10, AgeBand.Age8To10)]
    [InlineData(2015, 11, 10, AgeBand.Age11To12)]
    [InlineData(2013, 11, 10, AgeBand.Age13To14)]
    [InlineData(2012, 11, 11, AgeBand.Age13To14)] // ainda 13
    public void Faixa_etaria_deriva_do_nascimento(int y, int m, int d, AgeBand expected) =>
        Assert.Equal(expected, AgeBands.FromBirthDate(new DateOnly(y, m, d), Today));

    [Theory]
    [InlineData(2021, 1, 1)]
    [InlineData(2011, 11, 10)]
    public void Idade_fora_de_6_a_14_e_rejeitada(int y, int m, int d) =>
        Assert.Throws<DomainException>(() => NewStudent(new DateOnly(y, m, d)));

    [Fact]
    public void Aluno_exige_campos_cadastrais() =>
        Assert.Throws<DomainException>(() => NewStudent(new DateOnly(2016, 1, 1), rg: " "));

    [Fact]
    public void Aluno_nasce_sem_aprovacao_do_responsavel()
    {
        var student = NewStudent(new DateOnly(2016, 1, 1));

        Assert.False(student.GuardianApproved);
        student.ApproveByGuardian();
        Assert.True(student.GuardianApproved);
        Assert.Equal(AgeBand.Age8To10, student.AgeBandAt(Today));
        Assert.Equal<(Guid?, DateTimeOffset?)>((null, null), (student.GuardianApprovedBy, student.GuardianApprovedAt));
    }

    [Fact]
    public void Marcar_aprovacao_grava_quem_e_quando_manter_preserva_e_desmarcar_limpa()
    {
        var student = NewStudent(new DateOnly(2016, 1, 1));
        var admin = Guid.NewGuid();
        var at = new DateTimeOffset(2026, 12, 2, 10, 30, 0, TimeSpan.FromHours(-3));

        student.SetGuardianApproval(true, admin, at);
        Assert.Equal<(bool, Guid?, DateTimeOffset?)>((true, admin, at.ToUniversalTime()), (student.GuardianApproved, student.GuardianApprovedBy, student.GuardianApprovedAt));

        student.SetGuardianApproval(true, Guid.NewGuid(), at.AddDays(1));
        Assert.Equal<(Guid?, DateTimeOffset?)>((admin, at.ToUniversalTime()), (student.GuardianApprovedBy, student.GuardianApprovedAt));

        student.SetGuardianApproval(false, admin, at);
        Assert.Equal<(bool, Guid?, DateTimeOffset?)>((false, null, null), (student.GuardianApproved, student.GuardianApprovedBy, student.GuardianApprovedAt));
    }

    [Fact]
    public void Marcar_aprovacao_exige_o_administrador() =>
        Assert.Throws<DomainException>(() => NewStudent(new DateOnly(2016, 1, 1)).SetGuardianApproval(true, Guid.Empty, DateTimeOffset.UtcNow));

    [Fact]
    public void Questao_tem_quatro_alternativas_com_chaves_a_a_d_e_uma_correta()
    {
        var q = new Question(QuizType.Ambiental, AgeBand.Age8To10, "Enunciado", "Explicação", Options(1));

        Assert.Equal(["a", "b", "c", "d"], q.Options.Select(o => o.Key));
        Assert.Equal("b", Assert.Single(q.Options, o => o.IsCorrect).Key);
        Assert.Equal(QuestionStatus.Draft, q.Status);
    }

    [Fact]
    public void Questao_rejeita_numero_errado_de_alternativas_ou_corretas()
    {
        Assert.Throws<DomainException>(() => new Question(QuizType.Cultural, AgeBand.Age6To7, "E", "X", Options(0)[..3]));
        Assert.Throws<DomainException>(() => new Question(QuizType.Cultural, AgeBand.Age6To7, "E", "X", [("A", true), ("B", true), ("C", false), ("D", false)]));
        Assert.Throws<DomainException>(() => new Question(QuizType.Cultural, AgeBand.Age6To7, "E", "X", [("A", false), ("B", false), ("C", false), ("D", false)]));
    }

    [Fact]
    public void Editar_questao_aprovada_devolve_a_rascunho_e_aplica_os_novos_dados()
    {
        var q = new Question(QuizType.Ambiental, AgeBand.Age8To10, "Enunciado", "Explicação", Options(1));
        q.Approve();
        Assert.Equal(QuestionStatus.Approved, q.Status);

        q.Update(QuizType.Cultural, AgeBand.Age11To12, "Novo", "Nova explicação", [("W", false), ("X", false), ("Y", false), ("Z", true)]);

        Assert.Equal(QuestionStatus.Draft, q.Status);
        Assert.Equal(QuizType.Cultural, q.QuizType);
        Assert.Equal("Novo", q.Statement);
        Assert.Equal("d", Assert.Single(q.Options, o => o.IsCorrect).Key);
        Assert.Equal(["W", "X", "Y", "Z"], q.Options.Select(o => o.Label));
    }

    [Fact]
    public void Editar_questao_com_dado_invalido_lanca_e_preserva_a_aprovacao()
    {
        var q = new Question(QuizType.Ambiental, AgeBand.Age8To10, "Enunciado", "Explicação", Options(1));
        q.Approve();

        Assert.Throws<DomainException>(() => q.Update(QuizType.Ambiental, AgeBand.Age8To10, "E", "X", Options(0)[..3]));
        Assert.Throws<DomainException>(() => q.Update(QuizType.Ambiental, AgeBand.Age8To10, " ", "X", Options(0)));

        Assert.Equal(QuestionStatus.Approved, q.Status);
        Assert.Equal("Enunciado", q.Statement);
    }

    [Fact]
    public void Quiz_tem_os_cinco_tipos_do_contrato() =>
        Assert.Equal(["Ambiental", "Conhecimento", "Esportivo", "Cultural", "Diversidade"], Enum.GetNames<QuizType>());

    [Theory]
    [InlineData(0, 1, 100)]
    [InlineData(99, 1, 100)]
    [InlineData(100, 2, 300)]
    [InlineData(320, 3, 600)]
    public void Nivel_e_limiar_do_proximo_nivel(int xp, int level, int next)
    {
        Assert.Equal(level, LevelPolicy.LevelFor(xp));
        Assert.Equal(next, LevelPolicy.NextLevelXp(xp));
    }

    [Theory]
    [InlineData(1, "Novato")]
    [InlineData(3, "Explorador")]
    [InlineData(7, "Aventureiro")]
    [InlineData(12, "Mestre")]
    public void Nome_do_nivel(int level, string name) => Assert.Equal(name, LevelPolicy.LevelName(level));

    [Fact]
    public void Sessao_da_api_expira_e_e_revogada()
    {
        var now = DateTimeOffset.UtcNow;
        var session = new ApiSession(Guid.NewGuid(), "hash", now.AddHours(8));

        Assert.True(session.IsActive(now));
        Assert.False(session.IsActive(now.AddHours(8)));
        session.Revoke(now);
        Assert.False(session.IsActive(now));
    }

    [Fact]
    public void Update_casa_alternativas_por_chave_mesmo_com_lista_fora_de_ordem()
    {
        var q = new Question(QuizType.Ambiental, AgeBand.Age8To10, "Enunciado", "Explicação", Options(0));
        var field = typeof(Question).GetField("_options", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        ((List<QuestionOption>)field.GetValue(q)!).Reverse();

        q.Update(QuizType.Ambiental, AgeBand.Age8To10, "Enunciado", "Explicação", [("Um", false), ("Dois", true), ("Três", false), ("Quatro", false)]);

        Assert.Equal("Um", q.Options.Single(o => o.Key == "a").Label);
        Assert.Equal("Dois", q.Options.Single(o => o.Key == "b").Label);
        Assert.True(q.Options.Single(o => o.Key == "b").IsCorrect);
        Assert.Equal("Quatro", q.Options.Single(o => o.Key == "d").Label);
    }

    [Fact]
    public void Update_com_alternativa_em_branco_nao_altera_nada()
    {
        var q = new Question(QuizType.Ambiental, AgeBand.Age8To10, "Enunciado", "Explicação", Options(0));

        Assert.ThrowsAny<DomainException>(() => q.Update(QuizType.Cultural, AgeBand.Age6To7, "Novo", "Nova", [("Um", true), ("Dois", false), ("Três", false), (" ", false)]));

        Assert.Equal("Enunciado", q.Statement);
        Assert.Equal("A", q.Options.Single(o => o.Key == "a").Label);
    }
}
