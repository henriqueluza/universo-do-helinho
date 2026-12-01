using System.Text.RegularExpressions;
using Helinho.Application.Abstractions;
using Helinho.Application.Contracts;
using Microsoft.EntityFrameworkCore;
using Entity = Helinho.Domain.Entities.InventoryItem;

namespace Helinho.Application.Profile;

/// <summary>
/// Casos de uso do GET e POST /user/inventory. O POST substitui a seleção inteira do aluno do token, sem mesclar, e
/// responde com a seleção gravada (P10). Regras de P19 (PROPOSTA): até 20 itens; <c>id</c> e <c>slot</c> no formato do
/// contrato; um item por slot, só os 18 slots de <see cref="SlotTypes"/>, com o <c>type</c> do slot; <c>name</c>
/// obrigatório. O <c>id</c> não é conferido contra o catálogo do jogo (P12).
/// </summary>
public static partial class UserInventory
{
    /// <summary>Os 18 slots do avatar e o <c>type</c> fixo de cada um (rotas-api.md §3.5).</summary>
    public static readonly IReadOnlyDictionary<string, string> SlotTypes = new Dictionary<string, string>
    {
        ["perfil"] = "perfil",
        ["pele"] = "pele",
        ["corpo"] = "corpo",
        ["braco"] = "corpo",
        ["rosto"] = "rosto",
        ["cor-olhos"] = "cor-olhos",
        ["traco"] = "traco",
        ["cabelo"] = "cabelo",
        ["cor-cabelo"] = "cor",
        ["roupa"] = "roupa",
        ["cabeca"] = "acessorio",
        ["olhos"] = "acessorio",
        ["orelha"] = "acessorio",
        ["pescoco"] = "acessorio",
        ["costas"] = "acessorio",
        ["pernas"] = "acessorio",
        ["mao"] = "acessorio",
        ["mobilidade"] = "acessorio",
    };

    private const int MaxItems = 20;
    private const int MaxNameLength = 120;

    public static async Task<InventoryResponse?> GetAsync(
        IAppDbContext db, ICurrentStudent current, CancellationToken cancellationToken) =>
        await StudentExistsAsync(db, current.StudentId, cancellationToken)
            ? await ReadAsync(db, current.StudentId, cancellationToken)
            : null;

    /// <summary>Devolve null se o aluno não existe; lança <see cref="InvalidInventoryException"/> se a seleção é inválida.</summary>
    public static async Task<InventoryResponse?> ReplaceAsync(
        IAppDbContext db, ICurrentStudent current, InventoryRequest? request, CancellationToken cancellationToken)
    {
        var selected = Validate(request);
        var studentId = current.StudentId;
        if (!await StudentExistsAsync(db, studentId, cancellationToken))
        {
            return null;
        }

        db.InventoryItems.RemoveRange(await db.InventoryItems.Where(i => i.StudentId == studentId).ToListAsync(cancellationToken));
        db.InventoryItems.AddRange(selected.Select(i => new Entity(studentId, i.Id, i.Name, i.Type, i.Slot)));
        await db.SaveChangesAsync(cancellationToken);
        return await ReadAsync(db, studentId, cancellationToken);
    }

    private static IReadOnlyList<InventoryItem> Validate(InventoryRequest? request)
    {
        var selected = request?.Selected;
        if (selected is null || selected.Count > MaxItems || selected.Any(item => !IsValid(item)))
        {
            throw new InvalidInventoryException();
        }

        return selected.Select(i => i.Slot).Distinct(StringComparer.Ordinal).Count() == selected.Count
            ? selected
            : throw new InvalidInventoryException();
    }

    private static bool IsValid(InventoryItem? item) =>
        item is not null
        && item.Id is not null && ContractCode().IsMatch(item.Id)
        && item.Slot is not null && ContractCode().IsMatch(item.Slot)
        && SlotTypes.TryGetValue(item.Slot, out var type) && string.Equals(item.Type, type, StringComparison.Ordinal)
        && !string.IsNullOrWhiteSpace(item.Name) && item.Name.Length <= MaxNameLength;

    /// <summary>Formato de <c>id</c> e <c>slot</c> (P19); <c>\z</c> para não aceitar quebra de linha no fim.</summary>
    [GeneratedRegex(@"^[a-z0-9-]{1,40}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ContractCode();

    private static Task<bool> StudentExistsAsync(IAppDbContext db, Guid studentId, CancellationToken ct) =>
        // ignora-filtro: a API do jogo não tem ICurrentUser de painel; o escopo é o próprio aluno do token (Id).
        db.Students.IgnoreQueryFilters().AnyAsync(s => s.Id == studentId, ct);

    private static async Task<InventoryResponse> ReadAsync(IAppDbContext db, Guid studentId, CancellationToken ct) =>
        new(await db.InventoryItems.Where(i => i.StudentId == studentId).OrderBy(i => i.Slot).ThenBy(i => i.Type)
            .Select(i => new InventoryItem(i.ItemId, i.Name, i.Type, i.Slot)).ToListAsync(ct));
}

/// <summary>Seleção de inventário fora das regras do contrato; o endpoint traduz para 400.</summary>
public sealed class InvalidInventoryException : Exception;
