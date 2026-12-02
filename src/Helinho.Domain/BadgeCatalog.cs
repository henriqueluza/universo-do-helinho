namespace Helinho.Domain;

/// <summary>
/// Catálogo oficial de conquistas (P22): as seis que têm arte no jogo. O <c>id</c> do contrato é o identificador de arte,
/// então <c>visual</c> é igual ao código.
/// </summary>
public static class BadgeCatalog
{
    public const string AmigoDaNatureza = "amigo-da-natureza";
    public const string CemPerguntas = "cem-perguntas";
    public const string CurioDoMes = "curioso-do-mes";
    public const string LeitorDaLia = "leitor-da-lia";
    public const string Nivel10 = "nivel-10";
    public const string VisitouOAtelie = "visitou-o-atelie";

    public static readonly IReadOnlyList<(string Code, string Title)> All =
    [
        (AmigoDaNatureza, "Amigo da natureza"),
        (CemPerguntas, "Cem perguntas"),
        (CurioDoMes, "Curioso do mês"),
        (LeitorDaLia, "Leitor da Lia"),
        (Nivel10, "Nível 10"),
        (VisitouOAtelie, "Visitou o Ateliê"),
    ];
}
