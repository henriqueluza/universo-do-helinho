using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Helinho.Application.Profile;
using Helinho.Domain.Entities;
using Helinho.Infrastructure.Persistence;
using Helinho.UnitTests;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Helinho.IntegrationTests;

/// <summary>GET e POST /api/user/inventory (P10, P19): seleção por slot do avatar, substituição inteira, 400 fora das regras.</summary>
[Collection(PostgresCollection.Name)]
public class UserInventoryTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Item(string id, string name, string type, string slot) => new { id, name, type, slot };

    private static string Json(string id, string name, string type, string slot) =>
        JsonSerializer.Serialize(new { id, name, type, slot });

    [Fact]
    public async Task Get_de_aluno_sem_selecao_devolve_lista_vazia_no_contrato()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var web = factory.WithTestSessions();
        using var client = web.CreateStudentClient(await SeedStudentAsync(web));

        var response = await client.GetAsync("/api/user/inventory", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync(Ct);
        Assert.Empty(JsonUtilityContract.Verify(json));
        Assert.Equal(0, JsonSerializer.Deserialize<JsonElement>(json).GetProperty("selected").GetArrayLength());
    }

    [Fact]
    public async Task Post_substitui_a_lista_inteira_e_responde_com_a_gravada_igual_ao_get()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var web = factory.WithTestSessions();
        using var client = web.CreateStudentClient(await SeedStudentAsync(web));

        var first = await client.PostAsJsonAsync("/api/user/inventory", new
        {
            selected = new[] { Item("cabelo-03", "Cacheado", "cabelo", "cabelo"), Item("roupa-01", "Explorador", "roupa", "roupa") },
        }, Ct);
        var second = await client.PostAsJsonAsync("/api/user/inventory", new
        {
            selected = new[] { Item("cabelo-01", "Liso", "cabelo", "cabelo"), Item("rosto-02", "Sorriso", "rosto", "rosto") },
        }, Ct);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var postJson = await second.Content.ReadAsStringAsync(Ct);
        Assert.Empty(JsonUtilityContract.Verify(postJson));
        var getJson = await client.GetStringAsync("/api/user/inventory", Ct);
        Assert.Equal(Pairs(postJson), Pairs(getJson));
        Assert.Equal(["cabelo:cabelo:cabelo-01:Liso", "rosto:rosto:rosto-02:Sorriso"], Pairs(getJson)); // a roupa antiga saiu
    }

    [Fact]
    public async Task Dois_acessorios_em_slots_diferentes_sao_gravados_e_voltam_os_dois()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var web = factory.WithTestSessions();
        using var client = web.CreateStudentClient(await SeedStudentAsync(web));

        var response = await client.PostAsJsonAsync("/api/user/inventory", new
        {
            selected = new[] { Item("acess-02", "Boné", "acessorio", "cabeca"), Item("acess-03", "Óculos redondos", "acessorio", "olhos") },
        }, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            ["cabeca:acessorio:acess-02:Boné", "olhos:acessorio:acess-03:Óculos redondos"],
            Pairs(await client.GetStringAsync("/api/user/inventory", Ct)));
    }

    [Fact]
    public async Task Os_18_slots_com_ids_fora_do_catalogo_sao_aceitos_como_vieram()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var web = factory.WithTestSessions();
        using var client = web.CreateStudentClient(await SeedStudentAsync(web));
        // P12: o backend não conhece o catálogo; ids "-00" (Nenhum) e ids inventados passam do mesmo jeito.
        // Fronteiras aceitas: id com 40 caracteres e name com 120.
        var all = UserInventory.SlotTypes.Select(s => s.Key switch
        {
            "braco" => Item("nao-existe-no-jogo-99", "Peça desconhecida", s.Value, s.Key),
            "mao" => Item(new string('m', 40), new string('n', 120), s.Value, s.Key),
            _ => Item($"{s.Key}-00", "Nenhum", s.Value, s.Key),
        }).ToArray();

        var response = await client.PostAsJsonAsync("/api/user/inventory", new { selected = all }, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = Pairs(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(18, saved.Length);
        Assert.Contains("braco:corpo:nao-existe-no-jogo-99:Peça desconhecida", saved);
        Assert.Contains("mobilidade:acessorio:mobilidade-00:Nenhum", saved);
        Assert.Contains($"mao:acessorio:{new string('m', 40)}:{new string('n', 120)}", saved);
    }

    [Fact]
    public async Task Item_gravado_antes_dos_slots_volta_com_slot_vazio_e_nunca_null()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var web = factory.WithTestSessions();
        var studentId = await SeedStudentAsync(web);
        using var client = web.CreateStudentClient(studentId);
        await using (var scope = web.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "InventoryItems" ("Id", "StudentId", "ItemId", "Name", "Type")
                VALUES ({Guid.NewGuid()}, {studentId}, 'acess-02', 'Boné', 'acessorio')
                """, Ct);
        }

        var json = await client.GetStringAsync("/api/user/inventory", Ct);

        Assert.Empty(JsonUtilityContract.Verify(json));
        var item = Assert.Single(JsonSerializer.Deserialize<JsonElement>(json).GetProperty("selected").EnumerateArray());
        Assert.Equal(JsonValueKind.String, item.GetProperty("slot").ValueKind);
        Assert.Equal("", item.GetProperty("slot").GetString());
    }

    [Fact]
    public async Task Post_com_lista_vazia_limpa_a_selecao()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var web = factory.WithTestSessions();
        using var client = web.CreateStudentClient(await SeedStudentAsync(web));
        await client.PostAsJsonAsync("/api/user/inventory", new { selected = new[] { Item("pele-01", "Tom 1", "pele", "pele") } }, Ct);

        var response = await client.PostAsJsonAsync("/api/user/inventory", new { selected = Array.Empty<object>() }, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(Pairs(await client.GetStringAsync("/api/user/inventory", Ct)));
    }

    public static TheoryData<string> InvalidBodies => new()
    {
        // mais de 20 itens
        $$"""{"selected":[{{string.Join(",", Enumerable.Range(0, 21).Select(i => Json($"acess-{i:00}", "Peça", "acessorio", "cabeca")))}}]}""",
        // slot repetido, mesmo com ids diferentes
        $$"""{"selected":[{{Json("acess-02", "Boné", "acessorio", "cabeca")}},{{Json("acess-07", "Chapéu", "acessorio", "cabeca")}}]}""",
        // slot fora dos 18, type diferente do slot, slot ausente ou vazio
        $$"""{"selected":[{{Json("acess-02", "Boné", "acessorio", "chapeu")}}]}""",
        $$"""{"selected":[{{Json("cabelo-02", "Cacheado", "acessorio", "cabelo")}}]}""",
        $$"""{"selected":[{{Json("cor-02", "Castanho", "cabelo", "cor-cabelo")}}]}""",
        """{"selected":[{"id":"cabelo-02","name":"Cacheado","type":"cabelo"}]}""",
        $$"""{"selected":[{{Json("cabelo-02", "Cacheado", "cabelo", "")}}]}""",
        // id fora do formato
        $$"""{"selected":[{{Json("", "Sem id", "cabelo", "cabelo")}}]}""",
        $$"""{"selected":[{{Json("Cabelo-02", "Maiúscula", "cabelo", "cabelo")}}]}""",
        $$"""{"selected":[{{Json("cabelo_02", "Sublinhado", "cabelo", "cabelo")}}]}""",
        $$"""{"selected":[{{Json(new string('a', 41), "Longo", "cabelo", "cabelo")}}]}""",
        $$"""{"selected":[{{Json("cabelo-02\n", "Quebra de linha", "cabelo", "cabelo")}}]}""",
        // name vazio, só espaços ou acima de 120
        $$"""{"selected":[{{Json("cabelo-02", "", "cabelo", "cabelo")}}]}""",
        $$"""{"selected":[{{Json("cabelo-02", "   ", "cabelo", "cabelo")}}]}""",
        $$"""{"selected":[{{Json("cabelo-02", new string('n', 121), "cabelo", "cabelo")}}]}""",
        """{"selected":[{"id":"cabelo-02","name":"Sem tipo","slot":"cabelo"}]}""",
        """{"selected":[null]}""",
        """{"selected":null}""",
        """{}""",
    };

    [Theory]
    [MemberData(nameof(InvalidBodies))]
    public async Task Post_invalido_responde_400_e_nao_altera_a_selecao(string body)
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var web = factory.WithTestSessions();
        using var client = web.CreateStudentClient(await SeedStudentAsync(web));
        await client.PostAsJsonAsync("/api/user/inventory", new { selected = new[] { Item("pele-01", "Tom 1", "pele", "pele") } }, Ct);

        var response = await client.PostAsync("/api/user/inventory", new StringContent(body, System.Text.Encoding.UTF8, "application/json"), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("invalid_inventory", error.GetProperty("error").GetString());
        Assert.Equal(["pele:pele:pele-01:Tom 1"], Pairs(await client.GetStringAsync("/api/user/inventory", Ct)));
    }

    [Fact]
    public async Task Aluno_nunca_altera_o_inventario_de_outro()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        var web = factory.WithTestSessions();
        using var ana = web.CreateStudentClient(await SeedStudentAsync(web));
        using var bia = web.CreateStudentClient(await SeedStudentAsync(web));
        await ana.PostAsJsonAsync("/api/user/inventory", new { selected = new[] { Item("cabelo-03", "Cacheado", "cabelo", "cabelo") } }, Ct);

        await bia.PostAsJsonAsync("/api/user/inventory", new { selected = new[] { Item("cabelo-05", "Trança", "cabelo", "cabelo") } }, Ct);

        Assert.Equal(["cabelo:cabelo:cabelo-03:Cacheado"], Pairs(await ana.GetStringAsync("/api/user/inventory", Ct)));
        Assert.Equal(["cabelo:cabelo:cabelo-05:Trança"], Pairs(await bia.GetStringAsync("/api/user/inventory", Ct)));
    }

    [Fact]
    public async Task Sem_token_responde_401_e_aluno_inexistente_403()
    {
        await using var factory = new HelinhoWebFactory(postgres);
        await factory.EnsureDatabaseAsync();
        using var anonymous = factory.CreateClient();
        using var unknown = factory.WithTestSessions().CreateStudentClient(Guid.NewGuid());
        var body = JsonContent.Create(new { selected = Array.Empty<object>() });

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/user/inventory", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/user/inventory", body, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await unknown.GetAsync("/api/user/inventory", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await unknown.PostAsync("/api/user/inventory", body, Ct)).StatusCode);
    }

    private static string[] Pairs(string json) =>
        [.. JsonSerializer.Deserialize<JsonElement>(json).GetProperty("selected").EnumerateArray()
            .Select(i => $"{i.GetProperty("slot").GetString()}:{i.GetProperty("type").GetString()}:{i.GetProperty("id").GetString()}:{i.GetProperty("name").GetString()}")];

    private static async Task<Guid> SeedStudentAsync(WebApplicationFactory<Program> web)
    {
        await using var scope = web.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync(Ct);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var unit = new Unit($"Unidade {suffix}");
        var user = new AppUser { UserName = $"aluno{suffix}", UnitId = unit.Id };
        db.Users.Add(user);
        db.Units.Add(unit);
        var student = new Student(
            user.Id, unit.Id, $"P-{suffix}", "Aluno Fictício", "00.000.000-0", "000.000.000-00", "Rua Sintética, 1",
            new DateOnly(2016, 1, 1), "Responsável Fictício", "5A", new DateOnly(2026, 11, 10));
        db.Students.Add(student);
        await db.SaveChangesAsync(Ct);
        return student.Id;
    }
}
