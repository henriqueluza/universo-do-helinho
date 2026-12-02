using Helinho.Application.Identidade;
using Microsoft.AspNetCore.Identity;

namespace Helinho.Web.Panel;

/// <summary>Mensagens em português para os erros do Identity (o texto padrão vem em inglês).</summary>
public static class IdentityMensagens
{
    public static (string Campo, string Mensagem) Traduzir(IdentityError error) => Traduzir(error.Code);

    public static (string Campo, string Mensagem) Traduzir(string code) => code switch
    {
        "DuplicateUserName" => ("Input.UserName", "Já existe um usuário com este nome de usuário."),
        "InvalidUserName" => ("Input.UserName", "O nome de usuário tem caracteres não permitidos."),
        "DuplicateEmail" => ("Input.Email", "Já existe um usuário com este e-mail."),
        "InvalidEmail" => ("Input.Email", "Informe um e-mail válido."),
        "PasswordTooShort" => ("Input.Password", "A senha deve ter pelo menos 8 caracteres."),
        PoliticaDeSenha.TooLong => ("Input.Password", "A senha pode ter até 64 caracteres."),
        PoliticaDeSenha.TooCommon => ("Input.Password", "Esta senha é muito comum e fácil de adivinhar. Escolha outra."),
        PoliticaDeSenha.SameAsAccount => ("Input.Password", "A senha não pode ser igual ao usuário, à matrícula ou ao e-mail da conta."),
        _ => (string.Empty, "Não foi possível salvar. Revise os dados e tente de novo."),
    };
}
