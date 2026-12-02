using System.Net;
using System.Text.RegularExpressions;
using Helinho.Application.Painel;
using Helinho.Domain;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Helinho.IntegrationTests;

/// <summary>Missões diárias no painel (#15): listagem, edição com validação e missão genérica sem tipo.</summary>
[Collection(PostgresCollection.Name)]
public class MissoesPainelTests(PostgresFixture postgres)
{
    private static async Task<DailyQuest> SeedAsync(HelinhoWebFactory factory, string title, QuizType? type)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync(TestContext.Current.CancellationToken);
        var quest = new DailyQuest(title, 3, 20, type);
        db.DailyQuests.Add(quest);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return quest;
    }

    [Fact]
    public async Task Listagem_mostra_titulo_meta_xp_e_tipo_ou_generica()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var title = $"Missao-{Guid.NewGuid():N}";
        await SeedAsync(factory, title + "-a", QuizType.Esportivo);
        await SeedAsync(factory, title + "-g", null);
        using var client = factory.CreateClientAs(RoleNames.Master);

        var html = WebUtility.HtmlDecode(await client.GetStringAsync("/Missoes", TestContext.Current.CancellationToken));

        Assert.Contains(title + "-a", html);
        Assert.Contains("<td class=\"num\">3</td>", html);
        Assert.Contains("20 XP", html);
        Assert.Contains("Esportivo", html);
        Assert.Contains("Genérica", html);
    }

    [Fact]
    public async Task Edicao_grava_novos_valores_e_missao_generica_fica_sem_tipo()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var quest = await SeedAsync(factory, "Original", QuizType.Cultural);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var found = await ManageDailyQuests.UpdateAsync(db, quest.Id, " Novo título ", 5, 40, null, QuestKind.Streak, TestContext.Current.CancellationToken);

        Assert.True(found);
        var saved = await ManageDailyQuests.FindAsync(db, quest.Id, TestContext.Current.CancellationToken);
        Assert.Equal(new QuestRow(quest.Id, "Novo título", 5, 40, null, QuestKind.Streak), saved);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(-1, 10)]
    [InlineData(3, 0)]
    [InlineData(3, -5)]
    public void Meta_e_recompensa_precisam_ser_positivas(int target, int reward)
    {
        var quest = new DailyQuest("Missão", 3, 20, null);

        Assert.Throws<DomainException>(() => quest.Update("Missão", target, reward, null, QuestKind.Answer));
        Assert.Equal((3, 20), (quest.Target, quest.RewardXp));
    }

    [Fact]
    public async Task Tela_de_edicao_abre_e_missao_inexistente_da_404()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var quest = await SeedAsync(factory, "Editável", null);
        using var client = factory.CreateClientAs(RoleNames.Master);

        var ok = await client.GetAsync($"/Missoes/Editar/{quest.Id}", TestContext.Current.CancellationToken);
        var missing = await client.GetAsync($"/Missoes/Editar/{Guid.NewGuid()}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Cadastro_recusa_a_quarta_missao_e_a_tela_de_cadastro_abre()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        await SeedAsync(factory, "Base", null);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ct = TestContext.Current.CancellationToken;
        await db.DailyQuests.ExecuteDeleteAsync(ct); // as missões são globais: o limite vale para o banco todo

        for (var i = 0; i < DailyQuest.MaxCount; i++)
        {
            Assert.True(await ManageDailyQuests.CreateAsync(db, $"Missão {i}", 3, 20, null, (QuestKind)i, ct));
        }

        Assert.False(await ManageDailyQuests.CreateAsync(db, "Quarta", 3, 20, null, QuestKind.Answer, ct));
        Assert.Equal(DailyQuest.MaxCount, await db.DailyQuests.CountAsync(ct));
        Assert.Equal(
            [QuestKind.Answer, QuestKind.Correct, QuestKind.Streak],
            (await db.DailyQuests.AsNoTracking().OrderBy(q => q.Title).ToListAsync(ct)).Select(q => q.Kind));
        using var client = factory.CreateClientAs(RoleNames.Master);
        var html = await client.GetStringAsync("/Missoes", ct);
        Assert.DoesNotContain("Nova missão", html);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Missoes/Criar", ct)).StatusCode);
    }

    [Fact]
    public async Task Tela_de_cadastro_mostra_o_campo_tipo_e_recusa_a_quarta_com_mensagem_geral()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        await SeedAsync(factory, "Base", null);
        using var client = factory.CreateClientAs(RoleNames.Master);
        var ct = TestContext.Current.CancellationToken;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.DailyQuests.ExecuteDeleteAsync(ct);
            for (var i = 0; i < DailyQuest.MaxCount; i++)
            {
                db.DailyQuests.Add(new DailyQuest($"Missão {i}", 3, 20, null, QuestKind.Answer));
            }

            await db.SaveChangesAsync(ct);
        }

        var page = await client.GetStringAsync("/Missoes/Criar", ct);
        Assert.Contains("id=\"Input_Kind\"", page);
        foreach (var kind in Enum.GetValues<QuestKind>())
        {
            Assert.Contains($"value=\"{kind}\"", page);
        }

        var token = Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        var response = await client.PostAsync("/Missoes/Criar", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Input.Title"] = "Quarta",
            ["Input.Target"] = "3",
            ["Input.RewardXp"] = "20",
            ["Input.Kind"] = nameof(QuestKind.Streak),
        }), ct);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(ct));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Já existem três missões. Edite uma delas para mudar o que o jogo mostra.", html);
        Assert.DoesNotContain("exclua", html);
        Assert.Equal(DailyQuest.MaxCount, await ((AppDbContext)factory.Services.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>()).DailyQuests.CountAsync(ct));
    }

    [Fact]
    public void Tipo_de_missao_invalido_e_recusado()
    {
        Assert.Throws<DomainException>(() => new DailyQuest("M", 3, 20, null, (QuestKind)9));
    }
}
