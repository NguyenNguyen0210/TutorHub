using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.StudentWallets.Services;

public class StudentWalletService : IStudentWalletService
{
    private readonly IAppDbContext _context;
    private readonly ITransactionLock _transactionLock;

    public StudentWalletService(IAppDbContext context, ITransactionLock transactionLock)
    {
        _context = context;
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
    }

    public async Task<Wallet> GetOrCreateWalletAsync(
        Guid studentProfileId,
        DateTime now,
        CancellationToken cancellationToken = default)
    {
        var userId = await _context.StudentProfiles
            .AsNoTracking()
            .Where(s => s.Id == studentProfileId)
            .Select(s => (Guid?)s.UserId)
            .FirstOrDefaultAsync(cancellationToken);

        if (!userId.HasValue || userId.Value == Guid.Empty)
        {
            throw new NotFoundException(nameof(StudentProfile), studentProfileId);
        }

        return await EnsureLockedWalletAsync(studentProfileId, userId.Value, now, cancellationToken);
    }

    public async Task CreditRefundAsync(
        Guid studentProfileId,
        decimal amount,
        string referenceType,
        Guid? referenceId,
        string description,
        DateTime now,
        CancellationToken cancellationToken = default)
    {
        if (amount <= 0) return;

        var studentUserId = await _context.StudentProfiles
            .AsNoTracking()
            .Where(s => s.Id == studentProfileId)
            .Select(s => (Guid?)s.UserId)
            .FirstOrDefaultAsync(cancellationToken);

        if (!studentUserId.HasValue || studentUserId.Value == Guid.Empty)
        {
            throw new NotFoundException(nameof(StudentProfile), studentProfileId);
        }

        var wallet = await EnsureLockedWalletAsync(studentProfileId, studentUserId.Value, now, cancellationToken);
        await CreditRefundAsync(wallet, studentProfileId, studentUserId.Value, amount, referenceType, referenceId, description, now, reason: null, disputeId: null, createdByUserId: null, cancellationToken: cancellationToken);
    }

    public async Task CreditRefundAsync(
        Wallet? lockedStudentWallet,
        Guid studentProfileId,
        Guid studentUserId,
        decimal amount,
        string referenceType,
        Guid? referenceId,
        string description,
        DateTime now,
        string? reason = null,
        Guid? disputeId = null,
        Guid? createdByUserId = null,
        CancellationToken cancellationToken = default)
    {
        if (amount <= 0) return;

        if (studentUserId == Guid.Empty)
        {
            throw new ArgumentException("Student user ID must not be empty.", nameof(studentUserId));
        }

        var wallet = lockedStudentWallet
            ?? await EnsureLockedWalletAsync(studentProfileId, studentUserId, now, cancellationToken);

        if (wallet.StudentProfileId != studentProfileId)
        {
            wallet.StudentProfileId = studentProfileId;
        }

        var ledger = wallet.CreditAvailable(
            amount,
            now,
            new WalletLedgerEntry(
                WalletTransactionType.RefundCredit,
                ReferenceType: referenceType,
                ReferenceId: referenceId,
                Description: description,
                Reason: reason,
                CreatedByUserId: createdByUserId,
                DisputeId: disputeId));

        _context.WalletTransactions.Add(ledger);
    }

    private async Task<Wallet> EnsureLockedWalletAsync(
        Guid studentProfileId,
        Guid userId,
        DateTime now,
        CancellationToken cancellationToken)
    {
        if (_transactionLock.IsPostgres(_context))
        {
            // Race-safe lazy provisioning: ON CONFLICT DO NOTHING avoids 23505 under concurrent
            // first-time refunds or top-ups, followed by FOR UPDATE so callers serialize on the row.
            await _context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "Wallets" ("Id", "UserId", "StudentProfileId", "AvailableBalance", "PendingBalance", "WithdrawingBalance", "CreatedAt", "UpdatedAt")
                VALUES ({Guid.NewGuid()}, {userId}, {studentProfileId}, 0, 0, 0, {now}, {now})
                ON CONFLICT ("UserId") DO NOTHING
                """,
                cancellationToken);

            var wallet = await _context.Wallets
                .FromSqlInterpolated($"SELECT * FROM \"Wallets\" WHERE \"UserId\" = {userId} FOR UPDATE")
                .FirstAsync(cancellationToken);

            if (wallet.StudentProfileId != studentProfileId)
            {
                wallet.StudentProfileId = studentProfileId;
            }

            return wallet;
        }

        var existing = await _context.Wallets
            .FirstOrDefaultAsync(w => w.UserId == userId || w.StudentProfileId == studentProfileId, cancellationToken);

        if (existing != null)
        {
            if (existing.StudentProfileId != studentProfileId)
            {
                existing.StudentProfileId = studentProfileId;
            }

            return existing;
        }

        var created = new Wallet
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            StudentProfileId = studentProfileId,
            CreatedAt = now,
            UpdatedAt = now
        };
        _context.Wallets.Add(created);
        return created;
    }
}
