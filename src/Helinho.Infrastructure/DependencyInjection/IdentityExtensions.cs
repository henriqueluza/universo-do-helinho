using Helinho.Application.Administradores;
using Helinho.Application.Identidade;
using Helinho.Infrastructure.Identidade;
using Helinho.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Helinho.Infrastructure.DependencyInjection;

public static class IdentityExtensions
{
    /// <summary>Liga os stores do Identity ao <see cref="AppDbContext"/>, sem expor o tipo concreto à camada Web.</summary>
    public static IdentityBuilder AddAppIdentityStores(this IdentityBuilder builder) =>
        builder.AddEntityFrameworkStores<AppDbContext>();

    /// <summary>
    /// <see cref="PoliticaDeSenha"/> em todas as contas (#369): mínimo de 8 sem regra de composição nas opções do Identity,
    /// e o resto no <see cref="PoliticaDeSenhaValidator"/>, somado ao validador padrão.
    /// </summary>
    public static IdentityBuilder AddPoliticaDeSenha(this IdentityBuilder builder)
    {
        builder.Services.Configure<IdentityOptions>(o =>
        {
            o.Password.RequiredLength = PoliticaDeSenha.MinLength;
            o.Password.RequiredUniqueChars = 1;
            o.Password.RequireDigit = false;
            o.Password.RequireLowercase = false;
            o.Password.RequireUppercase = false;
            o.Password.RequireNonAlphanumeric = false;
        });
        return builder.AddPasswordValidator<PoliticaDeSenhaValidator>();
    }

    /// <summary>Casos de uso de administradores do painel e a porta sobre o Identity.</summary>
    public static IServiceCollection AddAdminAccounts(this IServiceCollection services)
    {
        services.AddScoped<IAdminAccountGateway, AdminAccountGateway>();
        services.AddScoped<IAdminInviteJobs, AdminInviteJobs>();
        services.AddScoped<CriarAdministradorHandler>();
        services.AddScoped<ConviteAbertoHandler>();
        services.AddScoped<ListarAdministradoresHandler>();
        services.AddScoped<FirstMasterAccount>();
        return services;
    }
}
