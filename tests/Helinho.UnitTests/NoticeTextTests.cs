using Helinho.Application.Push;

namespace Helinho.UnitTests;

/// <summary>Texto do aviso manual (ADR-0010 §7): NFKC, categorias Unicode, link, arroba, telefone e 5+ dígitos.</summary>
public class NoticeTextTests
{
    [Theory]
    [InlineData("Amanhã tem oficina de robótica às 14h.")]
    [InlineData("  Vem jogar o evento novo!  ")]
    [InlineData("Dia 12 de dezembro, sala 3, turma 5A.")]
    [InlineData("Hoje a atividade é no pátio")]
    public void Texto_comum_passa_e_sai_aparado(string raw) => Assert.Equal(raw.Trim(), NoticeText.Validate(raw).Body);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("linha um\nlinha dois")]
    [InlineData("linha um\r\nlinha dois")]
    [InlineData("com\ttab")]                      // Cc
    [InlineData("com​zero largura")]          // Cf
    [InlineData("com‮inversão")]             // Cf
    [InlineData("comprivado")]               // Co
    [InlineData("veja http://exemplo")]
    [InlineData("VEJA HTTPS://X")]
    [InlineData("entre em www.site")]
    [InlineData("acesse exemplo.com agora")]
    [InlineData("acesse exemplo.com.br agora")]
    [InlineData("ｈｔｔｐ://exemplo")]              // NFKC: largura total vira http
    [InlineData("escreva para fulano@exemplo")]
    [InlineData("escreva para fulano＠exemplo")]   // NFKC: arroba de largura total
    [InlineData("matrícula 12345")]
    [InlineData("matrícula １２３４５")]            // NFKC: dígitos de largura total
    [InlineData("matrícula ١٢٣٤٥")]                // \p{Nd}: dígitos arábico-índicos
    [InlineData("ligue (19) 9999-9999")]
    [InlineData("ligue 19 9999 9999")]
    [InlineData("ligue +55 19 99999-9999")]
    public void Texto_proibido_e_recusado_com_mensagem(string? raw)
    {
        var (body, error) = NoticeText.Validate(raw);

        Assert.Null(body);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void Limite_e_de_140_depois_do_Trim()
    {
        Assert.NotNull(NoticeText.Validate("  " + new string('a', 140) + "  ").Body);
        Assert.Null(NoticeText.Validate(new string('a', 141)).Body);
    }

    [Fact]
    public void Quatro_digitos_e_numeros_separados_passam()
    {
        Assert.NotNull(NoticeText.Validate("Encontro em 2026 às 14h, sala 3").Body);
        Assert.NotNull(NoticeText.Validate("Turmas 1, 2, 3 e 4 hoje").Body);
    }

    [Fact]
    public void Normaliza_em_NFKC()
    {
        Assert.Equal("Ao vivo hoje", NoticeText.Validate("Ａｏ ｖｉｖｏ hoje").Body);
    }
}
