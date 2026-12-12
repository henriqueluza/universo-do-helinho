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
    [InlineData("com\u200Bzero largura")]          // Cf
    [InlineData("com\u202Einversão")]             // Cf
    [InlineData("com\uE000privado")]               // Co
    [InlineData("com\u2028separador de linha")]   // Zl
    [InlineData("com\u2029separador de parágrafo")] // Zp
    [InlineData("com\U000E0041tag invisível")]    // Cf suplementar (tags)
    [InlineData("com\U000F0000uso privado")]      // Co do plano 15
    [InlineData("com\U0010FFFDuso privado")]      // Co do plano 16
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
    public void Par_substituto_solto_e_recusado_sem_lancar_excecao()
    {
        // Fora de InlineData: o xUnit serializa o dado do teste e troca o par solto por U+FFFD.
        foreach (var raw in new[] { "par solto " + (char)0xD800, "par solto " + (char)0xDC00 + " no meio" })
        {
            var (body, error) = NoticeText.Validate(raw);

            Assert.Null(body);
            Assert.False(string.IsNullOrWhiteSpace(error));
        }
    }

    [Fact]
    public void Texto_bruto_enorme_e_recusado_antes_de_normalizar() =>
        Assert.Null(NoticeText.Validate(new string(' ', 10_000) + "oi").Body);

    [Theory]
    [InlineData("a")]                       // limite inferior de 1 a 140
    [InlineData("ver x.a")]                 // sufixo de 1 letra não é domínio
    [InlineData("arquivo.abcdefg")]         // 7 letras: fora de 2 a 6, passa (brecha conhecida, defesa em profundidade)
    [InlineData("Oi 😀 vamos jogar")]       // emoji comum é permitido
    [InlineData("Se 3 < 5 & 2 > 1, ok")]    // < > & passam: a saída precisa ser codificada
    [InlineData("Dia 12-12-26")]            // 6 dígitos com separador: abaixo do limite de telefone
    public void Fronteiras_que_passam(string raw) => Assert.Equal(raw, NoticeText.Validate(raw).Body);

    [Theory]
    [InlineData("12-12-2026")]              // decisão: 8 dígitos com separador parecem telefone e são recusados
    [InlineData("12.12.2026")]
    [InlineData("Fim.Amanhã")]              // decisão: ponto sem espaço + 2 a 6 letras parece domínio
    public void Falsos_positivos_conhecidos_sao_recusados(string raw) => Assert.Null(NoticeText.Validate(raw).Body);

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
