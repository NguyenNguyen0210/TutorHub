using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TutorHub.Domain.Entities;

namespace TutorHub.Infrastructure.Persistence.Configurations;

public class TransactionConfiguration : IEntityTypeConfiguration<Transaction>
{
    public void Configure(EntityTypeBuilder<Transaction> builder)
    {
        builder.ToTable(table => table.HasCheckConstraint("CK_Transactions_Status",
            "\"Status\" IN ('Held', 'Released', 'Refunded', 'Pending', 'Succeeded', 'Failed')"));
        builder.HasKey(t => t.Id);

        builder.Ignore("CommissionRate");
        builder.Ignore("CommissionAmount");

        builder.Property(t => t.Amount)
            .HasPrecision(12, 2)
            .IsRequired();

        builder.Property(t => t.Type)
            .HasConversion<string>()
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(t => t.Status)
            .HasConversion<string>()
            .HasMaxLength(50)
            .IsRequired();

        // must match Enrollment.PlatformFeeRate (numeric(5,4)).
        builder.Property(t => t.PlatformFeeRate)
            .HasPrecision(5, 4)
            .IsRequired();

        builder.Property(t => t.PlatformFeeAmount)
            .HasPrecision(12, 2)
            .IsRequired();

        builder.Property(t => t.PayoutAmount)
            .HasPrecision(12, 2)
            .IsRequired();

        builder.Property(t => t.PaymentGatewayRef)
            .HasMaxLength(256);

        builder.Property(t => t.ExternalSettlementRef)
            .HasMaxLength(256);

        builder.Property(t => t.Description)
            .HasMaxLength(500);

        builder.Property(t => t.CreatedAt)
            .IsRequired();

        // Foreign keys & Relationships
        // one booking owns many transactions (payment + payouts +
        // refunds/reversals), so this is 1:N with a plain index — never unique.
        builder.HasOne(t => t.Booking)
            .WithMany(b => b.Transactions)
            .HasForeignKey(t => t.BookingId)
            .OnDelete(DeleteBehavior.Restrict);

        // one session owns many transactions over its life (payout +
        // refunds/reversals). 1:1 here made EF sever the payout FK when a second
        // transaction for the same session was added. Uniqueness of the single
        // payout is still enforced by the partial unique index below.
        builder.HasOne(t => t.Session)
            .WithMany()
            .HasForeignKey(t => t.SessionId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(t => t.RelatedTransaction)
            .WithMany()
            .HasForeignKey(t => t.RelatedTransactionId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);

        // plain (non-unique) index — many transactions share one BookingId.
        builder.HasIndex(t => t.BookingId);
        builder.HasIndex(t => t.DisputeId);
        builder.HasIndex(t => t.RelatedTransactionId);

        // Partial unique index: a session can have at most one payout transaction
        builder.HasIndex(t => t.SessionId)
            .IsUnique()
            .HasFilter("\"SessionId\" IS NOT NULL AND \"Type\" = 'SessionPayoutCredit'");

        // gateway refs are unique per payment attempt (nullable → partial index).
        builder.HasIndex(t => t.PaymentGatewayRef)
            .IsUnique()
            .HasFilter("\"PaymentGatewayRef\" IS NOT NULL");
    }
}
