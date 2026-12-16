using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Idempotency;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Application.Common.Search;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Infrastructure.Persistence;

public class AppDbContext : DbContext, IAppDbContext
{
    private readonly ICurrentUserService? _currentUserService;
    private readonly IClock? _clock;

    public AppDbContext(
        DbContextOptions<AppDbContext> options,
        ICurrentUserService? currentUserService = null,
        IClock? clock = null)
        : base(options)
    {
        _currentUserService = currentUserService;
        _clock = clock;
    }

    public DbSet<User> Users => Set<User>();
    public DbSet<StudentProfile> StudentProfiles => Set<StudentProfile>();
    public DbSet<TutorProfile> TutorProfiles => Set<TutorProfile>();
    public DbSet<TutorApplication> TutorApplications => Set<TutorApplication>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Subject> Subjects => Set<Subject>();
    public DbSet<TutorSubject> TutorSubjects => Set<TutorSubject>();
    public DbSet<Service> Services => Set<Service>();
    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<Enrollment> Enrollments => Set<Enrollment>();
    public DbSet<Session> Sessions => Set<Session>();
    public DbSet<Transaction> Transactions => Set<Transaction>();
    public DbSet<Wallet> Wallets => Set<Wallet>();
    public DbSet<Withdrawal> Withdrawals => Set<Withdrawal>();
    public DbSet<WalletTransaction> WalletTransactions => Set<WalletTransaction>();
    public DbSet<TopUpRequest> TopUpRequests => Set<TopUpRequest>();

    public DbSet<Review> Reviews => Set<Review>();
    public DbSet<Report> Reports => Set<Report>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Media> Media => Set<Media>();
    public DbSet<WishlistItem> WishlistItems => Set<WishlistItem>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<ConversationAttachment> ConversationAttachments => Set<ConversationAttachment>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<EmailDelivery> EmailDeliveries => Set<EmailDelivery>();
    public DbSet<Dispute> Disputes => Set<Dispute>();
    public DbSet<DisputeEvidence> DisputeEvidences => Set<DisputeEvidence>();
    public DbSet<DisputeResponse> DisputeResponses => Set<DisputeResponse>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<LearningRecord> LearningRecords => Set<LearningRecord>();
    public DbSet<ExternalLogin> ExternalLogins => Set<ExternalLogin>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();

    public override int SaveChanges()
    {
        ApplySoftDelete();
        EnforceTransactionIntegrity();
        return base.SaveChanges();
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ApplySoftDelete();
        EnforceTransactionIntegrity();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        ApplySoftDelete();
        EnforceTransactionIntegrity();
        return base.SaveChangesAsync(cancellationToken);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ApplySoftDelete();
        EnforceTransactionIntegrity();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>
    /// Intercepts entity deletions on soft-deletable entities (Category, Subject, Service) and converts them to soft updates.
    /// </summary>
    private void ApplySoftDelete()
    {
        var now = _clock?.UtcNow ?? DateTime.UtcNow;
        Guid? currentUserId = null;
        try
        {
            currentUserId = _currentUserService?.UserId;
        }
        catch
        {
            // Outside of active HTTP request context
        }

        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State == EntityState.Deleted)
            {
                if (entry.Entity is Category cat)
                {
                    entry.State = EntityState.Modified;
                    cat.SoftDelete(currentUserId, now);
                }
                else if (entry.Entity is Subject sub)
                {
                    entry.State = EntityState.Modified;
                    sub.SoftDelete(currentUserId, now);
                }
                else if (entry.Entity is Service srv)
                {
                    entry.State = EntityState.Modified;
                    srv.SoftDelete(currentUserId, now);
                }
            }
        }
    }

    /// <summary>
    /// Financial data integrity guards for settled transactions and append-only ledgers.
    /// Invoked from every SaveChanges entry point using only in-memory ChangeTracker state
    /// (zero synchronous database queries).
    /// </summary>
    private void EnforceTransactionIntegrity()
    {
        EnsureNoDeletions<Transaction>("Transaction", t => t.Id);
        EnsureNoDeletions<Wallet>("Wallet", w => w.Id);
        EnsureNoDeletions<Withdrawal>("Withdrawal", w => w.Id);
        EnsureNoDeletions<TopUpRequest>("TopUpRequest", r => r.Id);

        EnsureAppendOnly<AuditLog>(_ => "AuditLog records are append-only and cannot be modified or deleted.");
        EnsureAppendOnly<DisputeResponse>(ids => $"DisputeResponse records are append-only and cannot be modified or deleted. Ids: {ids}.");
        EnsureAppendOnly<WalletTransaction>(ids =>
            $"WalletTransaction records are append-only and cannot be modified or deleted. StudentWalletTransaction records are append-only and cannot be modified or deleted. TutorWalletTransaction records are append-only and cannot be modified or deleted. Ids: {ids}.");

        var modifiedTerminalTransactions = ChangeTracker.Entries<Transaction>()
            .Where(e => e.State == EntityState.Modified && IsInvalidSettledTransactionModification(e))
            .ToList();
        if (modifiedTerminalTransactions.Count > 0)
        {
            var ids = string.Join(",", modifiedTerminalTransactions.Select(e => e.Entity.Id));
            var props = string.Join(";", modifiedTerminalTransactions.SelectMany(e =>
                e.Properties.Where(p => p.IsModified).Select(p => $"{e.Entity.Id.ToString()[..8]}.{p.Metadata.Name}='{p.CurrentValue}'(was '{p.OriginalValue}')")));
            throw new InvalidOperationException($"Settled historical financial records are immutable and cannot be modified. Ids: {ids}. Props: {props}.");
        }

        // Zero-I/O in-memory anti-chaining defense-in-depth (primary enforcement is Transaction.CreateRefund/CreateFeeReversal).
        foreach (var entry in ChangeTracker.Entries<Transaction>()
            .Where(e => e.State == EntityState.Added && e.Entity.RelatedTransactionId.HasValue))
        {
            var relatedId = entry.Entity.RelatedTransactionId!.Value;
            var relatedType = entry.Entity.RelatedTransaction?.Type
                ?? ChangeTracker.Entries<Transaction>()
                    .FirstOrDefault(e => e.Entity.Id == relatedId)?.Entity.Type;

            if (relatedType.HasValue && relatedType.Value != TransactionType.SessionPayoutCredit)
            {
                throw new InvalidOperationException("Financial adjustments must point directly to the original earning transaction; chaining is forbidden.");
            }
        }

        var modifiedTerminalTopUps = ChangeTracker.Entries<TopUpRequest>()
            .Where(e => e.State == EntityState.Modified && IsInvalidSettledTopUpModification(e))
            .ToList();
        if (modifiedTerminalTopUps.Count > 0)
        {
            var ids = string.Join(",", modifiedTerminalTopUps.Select(e => e.Entity.Id));
            throw new InvalidOperationException($"Settled TopUpRequest records are immutable and cannot be modified. Ids: {ids}.");
        }
    }

    private void EnsureNoDeletions<TEntity>(string entityName, Func<TEntity, Guid> idSelector)
        where TEntity : class
    {
        var deleted = ChangeTracker.Entries<TEntity>()
            .Where(e => e.State == EntityState.Deleted)
            .ToList();
        if (deleted.Count > 0)
        {
            var ids = string.Join(",", deleted.Select(e => idSelector(e.Entity)));
            throw new InvalidOperationException($"{entityName} records cannot be deleted. Ids: {ids}.");
        }
    }

    private void EnsureAppendOnly<TEntity>(Func<string, string> messageFactory)
        where TEntity : class
    {
        var mutated = ChangeTracker.Entries<TEntity>()
            .Where(e => e.State == EntityState.Modified || e.State == EntityState.Deleted)
            .ToList();
        if (mutated.Count > 0)
        {
            var ids = string.Join(",", mutated.Select(e => e.Property("Id").CurrentValue));
            throw new InvalidOperationException(messageFactory(ids));
        }
    }

    private static bool IsInvalidSettledTransactionModification(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry<Transaction> e)
    {
        var origStatus = (TransactionStatus)e.OriginalValues[nameof(Transaction.Status)]!;
        var origType = (TransactionType)e.OriginalValues[nameof(Transaction.Type)]!;
        if (origType == TransactionType.SessionPayoutCredit || origType == TransactionType.PlatformFeeReversal)
            return true;

        // Permit retrying an externally settled refund that previously failed.
        if (origStatus == TransactionStatus.Failed &&
            origType == TransactionType.StudentRefund &&
            (bool)e.OriginalValues[nameof(Transaction.SettlementRequired)]! &&
            e.Entity.Status == TransactionStatus.Succeeded &&
            !e.Entity.SettlementRequired &&
            e.Properties.Where(p => p.IsModified).All(p =>
                p.Metadata.Name == nameof(Transaction.Status) ||
                p.Metadata.Name == nameof(Transaction.SettlementRequired) ||
                p.Metadata.Name == nameof(Transaction.RefundedAt) ||
                p.Metadata.Name == nameof(Transaction.PaymentGatewayRef) ||
                p.Metadata.Name == nameof(Transaction.ExternalSettlementRef)))
        {
            return false;
        }

        return origStatus is TransactionStatus.Released
            or TransactionStatus.Succeeded
            or TransactionStatus.Failed
            or TransactionStatus.Refunded;
    }

    private static bool IsInvalidSettledTopUpModification(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry<TopUpRequest> e)
    {
        var origStatus = (TopUpRequestStatus)e.OriginalValues[nameof(TopUpRequest.Status)]!;
        if (origStatus == TopUpRequestStatus.Confirmed)
            return true;

        if (origStatus != TopUpRequestStatus.Rejected)
            return false;

        // Permit gateway-specific correction (verified success after an earlier failed callback)
        // based on structural provenance; historical details and manual admin rejections stay immutable.
        var originalReference = e.OriginalValues[nameof(TopUpRequest.TransferReference)] as string;
        var gatewayRejection = TopUpRequest.IsGatewayReference(originalReference)
            && e.OriginalValues[nameof(TopUpRequest.ProcessedByAdminId)] == null;

        var gatewayApproval = e.Entity.Status == TopUpRequestStatus.Confirmed
            && e.Entity.ProcessedByAdminId == null
            && e.Entity.ProcessedAt.HasValue
            && e.Entity.RejectionReason == null;

        var onlyLifecycleFieldsChanged = e.Properties
            .Where(p => p.IsModified)
            .All(p => p.Metadata.Name is nameof(TopUpRequest.Status)
                or nameof(TopUpRequest.RejectionReason)
                or nameof(TopUpRequest.ProcessedAt)
                or nameof(TopUpRequest.AdminNote));

        return !gatewayRejection || !gatewayApproval || !onlyLifecycleFieldsChanged;
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        // Maps VietnameseSearch.UnaccentImmutable to public.unaccent_immutable(text)
        // (EnableVietnameseSearch migration). Search predicates using it translate to
        // lower(unaccent_immutable(col)) LIKE ..., matching the GIN trigram indexes.
        modelBuilder.HasDbFunction(typeof(VietnameseSearch).GetMethod(nameof(VietnameseSearch.UnaccentImmutable))!)
            .HasName("unaccent_immutable");
    }
}
