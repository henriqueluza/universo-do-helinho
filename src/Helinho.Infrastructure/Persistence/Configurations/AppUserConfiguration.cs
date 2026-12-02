using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Helinho.Infrastructure.Persistence.Configurations;

internal sealed class AppUserConfiguration : IEntityTypeConfiguration<AppUser>
{
    /// <summary>Nome do índice do e-mail no Identity; o código que trata a violação compara com ele.</summary>
    internal const string EmailIndex = "EmailIndex";

    public void Configure(EntityTypeBuilder<AppUser> b)
    {
        // #274 (ADR-0007 §4): um e-mail normalizado por conta, garantido no banco. Conta sem e-mail (aluno) fica fora do índice.
        b.HasIndex(u => u.NormalizedEmail)
            .HasDatabaseName(EmailIndex)
            .IsUnique()
            .HasFilter("\"NormalizedEmail\" IS NOT NULL");
    }
}
