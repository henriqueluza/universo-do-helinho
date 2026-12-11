using Helinho.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Helinho.Infrastructure.Persistence.Configurations;

internal sealed class LiveEventConfiguration : IEntityTypeConfiguration<LiveEvent>
{
    public void Configure(EntityTypeBuilder<LiveEvent> b)
    {
        b.HasKey(x => x.Id);
        b.Property(x => x.Title).HasMaxLength(120);
        b.Property(x => x.Subtitle).HasMaxLength(200);
        b.Property(x => x.QuizType).HasConversion<string>().HasMaxLength(20);
        // Sem valor padrão no modelo: quem cria o evento informa o instante (só a migração preenche os antigos).
        b.Property(x => x.CreatedAt).IsRequired();
    }
}

internal sealed class CuriosityConfiguration : IEntityTypeConfiguration<Curiosity>
{
    public void Configure(EntityTypeBuilder<Curiosity> b)
    {
        b.HasKey(x => x.Id);
        b.HasIndex(x => x.Code).IsUnique();
        b.Property(x => x.Code).HasMaxLength(40);
        b.Property(x => x.QuizType).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Text).HasMaxLength(500);
    }
}

internal sealed class DailyQuestConfiguration : IEntityTypeConfiguration<DailyQuest>
{
    public void Configure(EntityTypeBuilder<DailyQuest> b)
    {
        b.HasKey(x => x.Id);
        b.Property(x => x.Title).HasMaxLength(120);
        b.Property(x => x.QuizType).HasConversion<string>().HasMaxLength(20);
        // Texto minúsculo (`answer`, `correct`, `streak`), padrão `answer` (P21).
        b.Property(x => x.Kind)
            .HasConversion(k => k.ToString().ToLowerInvariant(), v => Enum.Parse<QuestKind>(v, true))
            .HasMaxLength(20).HasDefaultValue(QuestKind.Answer).IsRequired();
    }
}

internal sealed class QuestProgressConfiguration : IEntityTypeConfiguration<QuestProgress>
{
    public void Configure(EntityTypeBuilder<QuestProgress> b)
    {
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.StudentId, x.QuestId, x.Day }).IsUnique();
        b.HasOne<Student>().WithMany().HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<DailyQuest>().WithMany().HasForeignKey(x => x.QuestId).OnDelete(DeleteBehavior.Cascade);
    }
}
