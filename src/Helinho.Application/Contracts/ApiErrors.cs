namespace Helinho.Application.Contracts;

/// <summary>Corpo de erro padrão (P4). Vale para todas as rotas.</summary>
public sealed record ErrorResponse(string Error, string Message);

/// <summary>Códigos de erro do contrato (P4), num único lugar.</summary>
public static class ApiErrors
{
    public const string InvalidCredentials = "invalid_credentials";
    public const string TokenExpired = "token_expired";
    public const string Forbidden = "forbidden";
    public const string NotImplemented = "not_implemented";
    public const string InvalidQuizType = "invalid_quiz_type";
    public const string NoQuestions = "no_questions";
    public const string InvalidOption = "invalid_option";
    public const string QuestionNotCurrent = "question_not_current";
    public const string InvalidInventory = "invalid_inventory";
    public const string InvalidPushToken = "invalid_push_token";
    public const string ServiceUnavailable = "service_unavailable";

    public static ErrorResponse CreateInvalidCredentials() => new(InvalidCredentials, "Credencial inválida.");

    public static ErrorResponse CreateTokenExpired() => new(TokenExpired, "Sessão vencida ou ausente. Entre de novo.");

    public static ErrorResponse CreateForbidden() => new(Forbidden, "Sem permissão para esta operação.");

    public static ErrorResponse CreateNotImplemented() => new(NotImplemented, "Rota ainda não implementada.");

    public static ErrorResponse CreateInvalidQuizType() =>
        new(InvalidQuizType, "quiz_type obrigatório: ambiental, conhecimento, esportivo, cultural ou diversidade.");

    public static ErrorResponse CreateNoQuestions() => new(NoQuestions, "Sem perguntas disponíveis para este quiz.");

    public static ErrorResponse CreateInvalidOption() =>
        new(InvalidOption, "option_id inexistente nesta pergunta.");

    public static ErrorResponse CreateQuestionNotCurrent() =>
        new(QuestionNotCurrent, "Esta não é a pergunta corrente da sua sessão.");
    public static ErrorResponse CreateInvalidInventory() => new(
        InvalidInventory, "Seleção inválida: até 20 itens, id e slot em ^[a-z0-9-]{1,40}$, um item por slot do avatar, type igual ao do slot e name com até 120 caracteres.");

    public static ErrorResponse CreateInvalidPushToken() => new(
        InvalidPushToken, "token obrigatório (até 512 caracteres) e platform android ou ios.");

    public static ErrorResponse CreateServiceUnavailable() =>
        new(ServiceUnavailable, "Servidor ocupado. Tente de novo em alguns segundos.");
}
