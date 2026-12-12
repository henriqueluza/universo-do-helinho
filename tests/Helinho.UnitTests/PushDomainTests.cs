using Helinho.Domain;
using Helinho.Domain.Entities;

namespace Helinho.UnitTests;

/// <summary>Issue #451: invariantes das entidades do push (ADR-0010 §7 e §12).</summary>
public class PushDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Aviso_guarda_o_texto_aparado_e_nulo_de_unidade_e_todas()
    {
        var notice = new PushNotice(Guid.NewGuid(), null, $"  {new string('a', PushNotice.BodyMax)}  ", Now, Now.AddMinutes(5));

        Assert.Equal((null, PushNotice.BodyMax, null), (notice.UnitId, notice.Body!.Length, notice.SentAt));
    }

    [Theory]
    [InlineData(" ", 5, false)]
    [InlineData("x", 5, true)] // unidade Guid.Empty
    [InlineData("x", -1, false)] // envio antes da criação
    public void Aviso_invalido_e_recusado(string body, int sendInMinutes, bool emptyUnit) =>
        Assert.Throws<DomainException>(() =>
            new PushNotice(Guid.NewGuid(), emptyUnit ? Guid.Empty : Guid.NewGuid(), body, Now, Now.AddMinutes(sendInMinutes)));

    [Fact]
    public void Aviso_acima_de_140_caracteres_e_recusado() =>
        Assert.Throws<DomainException>(() => new PushNotice(Guid.NewGuid(), null, new string('a', PushNotice.BodyMax + 1), Now, Now));

    [Fact]
    public void Notificacao_exige_aluno_gatilho_conhecido_e_referencia_curta()
    {
        var day = DateOnly.FromDateTime(Now.UtcDateTime);
        Assert.Throws<DomainException>(() => new PushNotification(Guid.Empty, PushTrigger.Badge, "badge:x", day, Now));
        Assert.Throws<DomainException>(() => new PushNotification(Guid.NewGuid(), (PushTrigger)99, "badge:x", day, Now));
        Assert.Throws<DomainException>(() => new PushNotification(Guid.NewGuid(), PushTrigger.Badge, new string('x', 81), day, Now));
    }

    [Fact]
    public void Novo_registro_do_token_renova_RegisteredAt()
    {
        var token = new PushToken(Guid.NewGuid(), "token-sintetico", "android", Now.AddDays(-80));

        token.Renew(Now.ToOffset(TimeSpan.FromHours(-3)));

        Assert.Equal((Now, TimeSpan.Zero), (token.RegisteredAt, token.RegisteredAt.Offset));
    }

    [Fact]
    public void Cancelar_aviso_guarda_quando_e_quem_e_recusa_o_que_ja_saiu_ou_foi_cancelado()
    {
        var by = Guid.NewGuid();
        var notice = new PushNotice(Guid.NewGuid(), null, "Aviso", Now, Now.AddMinutes(5));
        notice.Cancel(Now, by);

        Assert.Equal((Now, by), (notice.CancelledAt, notice.CancelledBy));
        Assert.Throws<DomainException>(() => notice.Cancel(Now, by));

        var sent = new PushNotice(Guid.NewGuid(), null, "Aviso", Now, Now.AddMinutes(5));
        sent.MarkSent(Now, 1);
        Assert.Throws<DomainException>(() => sent.Cancel(Now, by));
    }
}
