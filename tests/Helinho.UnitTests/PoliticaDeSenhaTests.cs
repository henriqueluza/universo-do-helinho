using Helinho.Application.Identidade;
using Helinho.Infrastructure.Identidade;
using Helinho.Infrastructure.Seeding;
using Microsoft.Extensions.Configuration;

namespace Helinho.UnitTests;

/// <summary>Política de senha (#369, ADR-0007 §3, ASVS 5.0 6.2). Só senhas sintéticas.</summary>
public class PoliticaDeSenhaTests
{
    [Theory]
    [InlineData("cavalo bateria grampo")] // frase sem maiúscula, dígito nem símbolo
    [InlineData("abcdefgh-sintetica")]
    [InlineData("ÁrvoreÚmida")]
    public void Senha_sem_composicao_e_aceita(string senha) =>
        Assert.Empty(PoliticaDeSenhaValidator.Recusas(senha, ["aluno01", "aluno01@helinho.example", "2026001"]));

    [Fact]
    public void Maximo_e_64_caracteres()
    {
        Assert.Empty(PoliticaDeSenhaValidator.Recusas(new string('k', PoliticaDeSenha.MaxLength), []));
        Assert.Equal([PoliticaDeSenha.TooLong], PoliticaDeSenhaValidator.Recusas(new string('k', PoliticaDeSenha.MaxLength + 1), []));
    }

    [Theory]
    [InlineData("password")]
    [InlineData("PassWord")] // sem diferenciar maiúsculas
    [InlineData("12345678")]
    [InlineData(" baseball ")]
    public void Senha_comum_e_recusada(string senha) =>
        Assert.Equal([PoliticaDeSenha.TooCommon], PoliticaDeSenhaValidator.Recusas(senha, []));

    [Theory]
    [InlineData("Aluno.Ficticio")] // usuário
    [InlineData("20269999")] // matrícula
    [InlineData("RESPONSAVEL@example.org ")] // e-mail
    public void Senha_igual_a_dado_da_conta_e_recusada(string senha) =>
        Assert.Equal(
            [PoliticaDeSenha.SameAsAccount],
            PoliticaDeSenhaValidator.Recusas(senha, ["aluno.ficticio", null, "20269999", "responsavel@example.org"]));

    [Fact]
    public void Lista_embutida_tem_a_fonte_citada_e_mais_de_mil_senhas_todas_recusadas()
    {
        using var stream = typeof(PoliticaDeSenhaValidator).Assembly.GetManifestResourceStream("senhas-comuns.txt");
        Assert.NotNull(stream);
        var linhas = new StreamReader(stream).ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(linhas, l => l.StartsWith('#') && l.Contains("SecLists", StringComparison.Ordinal));
        var senhas = linhas.Where(l => !l.StartsWith('#')).SelectMany(l => l.Split(' ')).ToList();

        Assert.True(senhas.Count >= 1000, $"A lista tem {senhas.Count} senhas.");
        Assert.All(senhas, s => Assert.Contains(PoliticaDeSenha.TooCommon, PoliticaDeSenhaValidator.Recusas(s, [])));
    }

    [Theory]
    [InlineData(PeopleSeeder.PasswordVariable, "curta1", "")]
    [InlineData(PeopleSeeder.PasswordVariable, "password1", "")]
    [InlineData(PeopleSeeder.StudentPasswordVariable, "Seed-Sintetica-Longa-1", "football")]
    public async Task Seed_recusa_senha_fora_da_politica_antes_de_gravar(string variavel, string senha, string senhaAluno)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [PeopleSeeder.PasswordVariable] = senha,
            [PeopleSeeder.StudentPasswordVariable] = senhaAluno,
        }).Build();
        var seeder = new PeopleSeeder(null!, null!, configuration); // recusa antes de tocar no banco

        var erro = await Assert.ThrowsAsync<InvalidOperationException>(() => seeder.SeedAsync(TestContext.Current.CancellationToken));

        Assert.Contains(variavel, erro.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(senha, erro.Message, StringComparison.Ordinal);
    }
}
