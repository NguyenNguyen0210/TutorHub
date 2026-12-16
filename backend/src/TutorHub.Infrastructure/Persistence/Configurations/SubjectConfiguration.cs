using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TutorHub.Domain.Entities;

namespace TutorHub.Infrastructure.Persistence.Configurations;

public class SubjectConfiguration : IEntityTypeConfiguration<Subject>
{
    public void Configure(EntityTypeBuilder<Subject> builder)
    {
        builder.HasKey(s => s.Id);

        builder.Property(s => s.Name)
            .IsRequired()
            .HasMaxLength(100);

        // Case-insensitive partial unique index UX_Subjects_ActiveName on ("CategoryId", LOWER("Name"))
        // WHERE "IsDeleted" = false is managed via raw SQL migration (PostgreSQL functional index).
        // Do not declare a case-sensitive HasIndex(s => new { s.Name, s.CategoryId }) here.

        builder.Property(s => s.IsActive)
            .IsRequired();

        // Soft Delete configuration & Global Query Filter
        builder.Property(s => s.IsDeleted)
            .IsRequired()
            .HasDefaultValue(false);

        builder.HasIndex(s => s.IsDeleted);

        builder.HasQueryFilter(s => !s.IsDeleted);

        builder.HasOne(s => s.Category)
            .WithMany(c => c.Subjects)
            .HasForeignKey(s => s.CategoryId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
