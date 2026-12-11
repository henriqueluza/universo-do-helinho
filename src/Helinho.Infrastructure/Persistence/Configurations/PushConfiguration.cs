using Helinho.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Helinho.Infrastructure.Persistence.Configurations;

internal sealed class PushNotificationConfiguration : IEntityTypeConfiguration<PushNotification>
{
    public void Configure(EntityTypeBuilder<PushNotification> b)
    {
        b.HasKey(x => x.Id);
        // Texto do payload da fila (ADR-0010 §8.1): event_new, event_ending, daily_quests, badge, notice.
        b.Property(x => x.Trigger).HasConversion(t => ToText(t), v => Enum.Parse<PushTrigger>(v.Replace("_", ""), true)).HasMaxLength(20);
        b.Property(x => x.RefKey).HasMaxLength(PushNotification.RefKeyMax);
        b.Property(x => x.LocalDay).HasColumnType("date");
        b.HasOne<Student>().WithMany().HasForeignKey(x => x.StudentId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.StudentId, x.Trigger, x.RefKey }).IsUnique();
        // Limite de 1 automática por aluno por dia (ADR-0010 §6), última defesa; o aviso manual fica fora.
        b.HasIndex(x => new { x.StudentId, x.LocalDay }).IsUnique().HasFilter("\"Trigger\" <> 'notice'");
    }

    private static string ToText(PushTrigger trigger) =>
        string.Concat(trigger.ToString().Select((c, i) => i > 0 && char.IsUpper(c) ? $"_{c}" : $"{c}")).ToLowerInvariant();
}

internal sealed class PushNoticeConfiguration : IEntityTypeConfiguration<PushNotice>
{
    public void Configure(EntityTypeBuilder<PushNotice> b)
    {
        b.HasKey(x => x.Id);
        b.Property(x => x.Body).HasMaxLength(PushNotice.BodyMax);
        // Autor e quem cancelou sem chave estrangeira para AspNetUsers, como a aprovação do responsável (ADR-0007): o id é o registro.
        b.HasOne<Unit>().WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Restrict);
    }
}
