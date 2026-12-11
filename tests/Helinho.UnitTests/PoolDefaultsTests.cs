using System.Text.RegularExpressions;
using Helinho.Infrastructure.DependencyInjection;
using Npgsql;

namespace Helinho.UnitTests;

/// <summary>
/// Issue #483 (teste de carga #473, achados 3 e 4): pool explícito com folga para administração e réplicas, e sem
/// <c>DISCARD ALL</c> a cada devolução de conexão, salvo valor explícito na connection string.
/// </summary>
public partial class PoolDefaultsTests
{
    private const string Synthetic = "Host=banco.exemplo.test;Database=helinho;Username=helinho;Timeout=5;Command Timeout=30";

    private static NpgsqlConnectionStringBuilder Parse(string? connectionString) => new(connectionString);

    [Fact]
    public void Sem_valor_explicito_o_pool_fica_em_40_sem_reset_e_o_resto_nao_muda()
    {
        var result = Parse(DomainPersistenceExtensions.WithPoolDefaults(Synthetic));

        Assert.Equal((40, true), (result.MaxPoolSize, result.NoResetOnClose));
        Assert.Equal(("banco.exemplo.test", "helinho", 5, 30), (result.Host, result.Database, result.Timeout, result.CommandTimeout));
    }

    /// <summary>Só a aritmética do ADR-0011 §6 com constantes locais: o <c>max_connections</c> real se confere com <c>SHOW max_connections</c>.</summary>
    [Fact]
    public void Duas_replicas_cheias_deixam_folga_no_max_connections_padrao_do_PostgreSQL()
    {
        const int maxConnections = 100, replicas = 2, reservaAdministracao = 20;

        Assert.True(replicas * DomainPersistenceExtensions.MaxPoolSizePerReplica + reservaAdministracao <= maxConnections);
    }

    [Theory]
    [InlineData("Maximum Pool Size=10")]
    [InlineData("MaxPoolSize=10")]
    public void Tamanho_explicito_do_pool_e_respeitado(string setting) =>
        Assert.Equal(10, Parse(DomainPersistenceExtensions.WithPoolDefaults($"{Synthetic};{setting}")).MaxPoolSize);

    [Theory]
    [InlineData("No Reset On Close=false")]
    [InlineData("NoResetOnClose=false")]
    public void Reset_explicito_e_respeitado(string setting) =>
        Assert.False(Parse(DomainPersistenceExtensions.WithPoolDefaults($"{Synthetic};{setting}")).NoResetOnClose);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Connection_string_ausente_passa_sem_alteracao(string? connectionString) =>
        Assert.Equal(connectionString, DomainPersistenceExtensions.WithPoolDefaults(connectionString));

    /// <summary>
    /// Sem o reset, estado de sessão vaza para a próxima requisição que pegar a mesma conexão. Este teste barra o código
    /// que o cria; quem precisar dele troca para a versão de transação (<c>SET LOCAL</c>, <c>pg_advisory_xact_lock</c>).
    /// Barreira auxiliar, não prova: pega os casos comuns por texto e não analisa SQL montado em tempo de execução.
    /// </summary>
    [Fact]
    public void Nenhum_codigo_cria_estado_de_sessao_na_conexao()
    {
        var src = Path.Combine(RepoRoot(), "src");
        var achados = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(path => SessionState().Matches(File.ReadAllText(path)).Select(m => $"{Path.GetRelativePath(src, path)}: {m.Value}"))
            .ToList();

        Assert.Empty(achados);
    }

    [GeneratedRegex(@"pg_(try_)?advisory_lock(_shared)?\s*\(|\bLISTEN\s|CREATE\s+(TEMP|TEMPORARY)\s|\bPREPARE\s+\w+\s+AS\b|\bWITH\s+HOLD\b|set_config\s*\(|\bSET\s+SESSION\b|\bSET\s+(search_path|role|statement_timeout|lock_timeout|TIME\s+ZONE)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SessionState();

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "docs", "design"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Raiz do repositório não encontrada.");
    }
}
