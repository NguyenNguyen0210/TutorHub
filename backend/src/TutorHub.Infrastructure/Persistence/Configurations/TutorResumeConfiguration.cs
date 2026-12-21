using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TutorHub.Domain.Entities;

namespace TutorHub.Infrastructure.Persistence.Configurations;

public sealed class TutorResumeConfiguration : IEntityTypeConfiguration<TutorEducation>,
    IEntityTypeConfiguration<TutorCertification>, IEntityTypeConfiguration<TutorExperience>
{
    public void Configure(EntityTypeBuilder<TutorEducation> b)
    {
        ConfigureReview(b);
        b.Property(x => x.StudyStatus).HasConversion<string>();
        b.HasOne(x => x.TutorProfile).WithMany(x => x.Educations).HasForeignKey(x => x.TutorProfileId);
    }

    public void Configure(EntityTypeBuilder<TutorCertification> b)
    {
        ConfigureReview(b);
        b.HasOne(x => x.TutorProfile).WithMany(x => x.Certifications).HasForeignKey(x => x.TutorProfileId);
    }

    public void Configure(EntityTypeBuilder<TutorExperience> b)
    {
        b.HasOne<TutorProfile>().WithMany(x => x.Experiences).HasForeignKey(x => x.TutorProfileId);
    }

    private static void ConfigureReview<T>(EntityTypeBuilder<T> b) where T : TutorQualification
    {
        b.Property(x => x.Status).HasConversion<string>().IsConcurrencyToken();
        b.HasIndex(x => new { x.TutorProfileId, x.Status });
        b.HasIndex(x => new { x.Status, x.SubmittedAt });
        b.HasIndex(x => x.ReplacesId).IsUnique().HasFilter("\"Status\" = 'Pending'");
        b.HasOne<T>().WithMany().HasForeignKey(x => x.ReplacesId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Media>().WithMany().HasForeignKey(x => x.EvidenceMediaId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.ReviewedByAdminId).OnDelete(DeleteBehavior.Restrict);
    }
}
