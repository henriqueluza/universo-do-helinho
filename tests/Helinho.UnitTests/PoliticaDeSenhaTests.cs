using Helinho.Application.Identidade;
using Helinho.Infrastructure.Identidade;
using Helinho.Infrastructure.Seeding;
using Microsoft.Extensions.Configuration;

namespace Helinho.UnitTests;

/// <summary>Política de senha (#369, ADR-0007 §3, ASVS 5.0 6.2.1, 6.2.4, 6.2.5 e 6.2.11). Só senhas sintéticas.</summary>
public class PoliticaDeSenhaTests
{
    [Theory]
    [InlineData("cavalo bateria grampo", true)] // frase sem maiúscula, dígito nem símbolo
    [InlineData("abcdefg", false)]
    [InlineData("Ab1!xy", false)] // aceita pela política antiga
    [InlineData("Baseball", false)] // senha comum
    public void Minimo_e_8_sem_regra_de_composicao(string senha, bool dentro) =>
        Assert.Equal(dentro, PoliticaDeSenhaValidator.DentroDaPolitica(senha));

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
    [InlineData("123456789")] // do topo da fonte, com 8 ou mais caracteres
    [InlineData("iloveyou")]
    [InlineData(" baseball ")] // sem os espaços das pontas
    public void Senha_comum_e_recusada(string senha) =>
        Assert.Equal([PoliticaDeSenha.TooCommon], PoliticaDeSenhaValidator.Recusas(senha, []));

    [Fact]
    public void Lista_embutida_cita_a_fonte_e_toda_senha_dela_e_recusada()
    {
        using var stream = typeof(PoliticaDeSenhaValidator).Assembly.GetManifestResourceStream("senhas-comuns.txt");
        Assert.NotNull(stream);
        var linhas = new StreamReader(stream).ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var cabecalho = string.Join('\n', linhas.Where(l => l.StartsWith('#')));
        Assert.Contains("SecLists", cabecalho, StringComparison.Ordinal);
        Assert.Contains("licença MIT", cabecalho, StringComparison.Ordinal);
        Assert.Contains("913b327317496d062bcc7cace524aaad8a693be2", cabecalho, StringComparison.Ordinal);
        var senhas = linhas.Where(l => !l.StartsWith('#')).SelectMany(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToList();

        Assert.True(senhas.Count >= 1000, $"A lista tem {senhas.Count} senhas.");
        Assert.All(senhas, s => Assert.Contains(PoliticaDeSenha.TooCommon, PoliticaDeSenhaValidator.Recusas(s.ToUpperInvariant(), [])));
    }

    [Theory]
    [InlineData("Aluno.Ficticio")] // usuário, sem diferenciar maiúsculas
    [InlineData("20269999")] // matrícula
    [InlineData(" RESPONSAVEL@example.org ")] // e-mail, sem os espaços das pontas
    public void Senha_igual_a_dado_da_conta_e_recusada(string senha) =>
        Assert.Equal(
            [PoliticaDeSenha.SameAsAccount],
            PoliticaDeSenhaValidator.Recusas(senha, ["aluno.ficticio", null, " 20269999", "responsavel@example.org"]));

    [Theory]
    [InlineData("aluno.ficticio2")] // contém o usuário, mas não é igual
    [InlineData("cavalo bateria grampo")]
    public void Senha_diferente_dos_dados_da_conta_e_aceita(string senha) =>
        Assert.Empty(PoliticaDeSenhaValidator.Recusas(senha, ["aluno.ficticio", null, "", "   ", "20269999"]));

    [Theory]
    [InlineData(PeopleSeeder.PasswordVariable, "curta1", "")]
    [InlineData(PeopleSeeder.StudentPasswordVariable, "Seed-Sintetica-Longa-1", "curta2")]
    [InlineData(PeopleSeeder.PasswordVariable, "password1", "")] // senha comum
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
        Assert.DoesNotContain(senhaAluno is "" ? senha : senhaAluno, erro.Message, StringComparison.Ordinal);
    }
}
