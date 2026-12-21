using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TutorHub.Domain.Entities;

namespace TutorHub.Infrastructure.Persistence.Configurations;

public sealed class ReminderConfiguration : IEntityTypeConfiguration<Reminder>
{
    public void Configure(EntityTypeBuilder<Reminder> builder)
    {
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Type).HasConversion<string>().HasMaxLength(32);
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(16);
        builder.HasOne(r => r.Session).WithMany().HasForeignKey(r => r.SessionId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(r => new { r.DueAt, r.Id }).HasFilter("\"Status\" = 'Pending'");
        // Include Status in the key so EF orders cancellation before a replacement insert.
        builder.HasIndex(r => new { r.SessionId, r.Type, r.Status })
            .IsUnique().HasFilter("\"Status\" = 'Pending'");
    }
}
