using Helinho.Application.Identidade;
using Helinho.Infrastructure.Identidade;
using Helinho.Infrastructure.Persistence;
using Helinho.Infrastructure.Seeding;
using Microsoft.Extensions.Configuration;

namespace Helinho.UnitTests;

/// <summary>Política de senha (#369, ADR-0007 §3, ASVS 5.0 6.2.1 e 6.2.5). Só senhas sintéticas.</summary>
public class PoliticaDeSenhaTests
{
    [Theory]
    [InlineData("cavalo bateria grampo", true)] // frase sem maiúscula, dígito nem símbolo
    [InlineData("abcdefgh", true)]
    [InlineData("abcdefg", false)]
    [InlineData("Ab1!xy", false)] // aceita pela política antiga
    public void Minimo_e_8_sem_regra_de_composicao(string senha, bool dentro) =>
        Assert.Equal(dentro, PoliticaDeSenhaValidator.DentroDaPolitica(senha));

    [Fact]
    public async Task Maximo_e_64_caracteres()
    {
        var validator = new PoliticaDeSenhaValidator();

        var no64 = await validator.ValidateAsync(null!, new AppUser(), new string('k', PoliticaDeSenha.MaxLength));
        var no65 = await validator.ValidateAsync(null!, new AppUser(), new string('k', PoliticaDeSenha.MaxLength + 1));

        Assert.True(no64.Succeeded);
        Assert.Equal(PoliticaDeSenha.TooLong, Assert.Single(no65.Errors).Code);
        Assert.False(PoliticaDeSenhaValidator.DentroDaPolitica(new string('k', PoliticaDeSenha.MaxLength + 1)));
    }

    [Theory]
    [InlineData(PeopleSeeder.PasswordVariable, "curta1", "")]
    [InlineData(PeopleSeeder.StudentPasswordVariable, "Seed-Sintetica-Longa-1", "curta2")]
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
        Assert.DoesNotContain(senhaAluno is "" ? senha : senhaAluno, erro.Message, StringComparison.Ordinal);
    }
}
