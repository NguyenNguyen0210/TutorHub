using Microsoft.EntityFrameworkCore;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.StudentWallets.Services;

public class StudentWalletService : IStudentWalletService
{
    private readonly IAppDbContext _context;

    public StudentWalletService(IAppDbContext context)
    {
        _context = context;
    }

    private static bool IsPostgres(IAppDbContext context) =>
        context.Database != null && string.Equals(
            context.Database.ProviderName,
            "Npgsql.EntityFrameworkCore.PostgreSQL",
            StringComparison.Ordinal);

    public async Task EnsureWalletExistsAsync(
        Guid studentProfileId,
        Guid studentUserId,
        DateTime now,
        CancellationToken cancellationToken = default)
    {
        if (studentProfileId == Guid.Empty)
        {
            throw new ArgumentException("Student profile ID must not be empty.", nameof(studentProfileId));
        }

        if (studentUserId == Guid.Empty)
        {
            throw new ArgumentException("Student user ID must not be empty.", nameof(studentUserId));
        }

        if (IsPostgres(_context))
        {
            await InsertWalletIfMissingAsync(studentProfileId, studentUserId, now, cancellationToken);
            return;
        }

        var exists = await _context.Wallets.AnyAsync(w => w.UserId == studentUserId, cancellationToken);
        if (!exists)
        {
            _context.Wallets.Add(new Wallet
            {
                Id = Guid.NewGuid(),
                UserId = studentUserId,
                StudentProfileId = studentProfileId,
                CreatedAt = now,
                UpdatedAt = now
            });
        }
    }

    public async Task<Guid> EnsureWalletIdAsync(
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

        if (IsPostgres(_context))
        {
            var existing = await _context.Wallets
                .AsNoTracking()
                .Where(w => w.UserId == userId.Value)
                .Select(w => new { w.Id, w.StudentProfileId })
                .FirstOrDefaultAsync(cancellationToken);

            if (existing == null)
            {
                await InsertWalletIfMissingAsync(studentProfileId, userId.Value, now, cancellationToken);

                existing = await _context.Wallets
                    .AsNoTracking()
                    .Where(w => w.UserId == userId.Value)
                    .Select(w => new { w.Id, w.StudentProfileId })
                    .FirstAsync(cancellationToken);
            }

            if (existing.StudentProfileId.HasValue && existing.StudentProfileId.Value != studentProfileId)
            {
                throw new InvalidOperationException(
                    $"Wallet '{existing.Id}' for User '{userId.Value}' is already linked to another StudentProfile '{existing.StudentProfileId.Value}'.");
            }

            if (existing.StudentProfileId is null)
            {
                // Backfill missing StudentProfileId on legacy unified wallets without touching balances.
                await _context.Wallets
                    .Where(w => w.Id == existing.Id && w.StudentProfileId == null)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(w => w.StudentProfileId, studentProfileId)
                        .SetProperty(w => w.UpdatedAt, now), cancellationToken);
            }

            return existing.Id;
        }

        var wallet = await EnsureNonPostgresWalletAsync(studentProfileId, userId.Value, now, cancellationToken);
        return wallet.Id;
    }

    public Task CreditRefundAsync(
        Wallet? studentWallet,
        Guid studentProfileId,
        Guid studentUserId,
        decimal amount,
        DateTime now,
        WalletLedgerEntry entry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.Type != WalletTransactionType.RefundCredit)
        {
            throw new ArgumentException(
                $"Refund credit requires '{WalletTransactionType.RefundCredit}', but received '{entry.Type}'.",
                nameof(entry));
        }

        if (entry.WithdrawalId.HasValue)
        {
            throw new ArgumentException(
                "Refund ledger entry must not contain withdrawal metadata (WithdrawalId).",
                nameof(entry));
        }

        if (amount <= 0)
        {
            return Task.CompletedTask;
        }

        if (studentProfileId == Guid.Empty)
        {
            throw new ArgumentException("Student profile ID must not be empty.", nameof(studentProfileId));
        }

        if (studentUserId == Guid.Empty)
        {
            throw new ArgumentException("Student user ID must not be empty.", nameof(studentUserId));
        }

        if (studentWallet is null)
        {
            throw new InvalidOperationException(
                $"A tracked student wallet for User '{studentUserId}' is required before crediting a positive refund. " +
                "Call EnsureWalletExistsAsync and load the wallet first.");
        }

        if (studentWallet.UserId != studentUserId ||
            (studentWallet.StudentProfileId.HasValue && studentWallet.StudentProfileId.Value != studentProfileId))
        {
            throw new InvalidOperationException(
                $"Student wallet '{studentWallet.Id}' does not belong to StudentProfile '{studentProfileId}' (User '{studentUserId}').");
        }

        if (_context is DbContext efContext && efContext.Entry(studentWallet).State == EntityState.Detached)
        {
            throw new InvalidOperationException(
                $"Student wallet '{studentWallet.Id}' must be tracked by the current DbContext.");
        }

        if (studentWallet.StudentProfileId is null)
        {
            studentWallet.StudentProfileId = studentProfileId;
        }

        var ledger = studentWallet.CreditAvailable(amount, now, entry);
        _context.WalletTransactions.Add(ledger);
        return Task.CompletedTask;
    }

    private Task InsertWalletIfMissingAsync(
        Guid studentProfileId,
        Guid userId,
        DateTime now,
        CancellationToken cancellationToken) =>
        _context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "Wallets" ("Id", "UserId", "StudentProfileId", "AvailableBalance", "PendingBalance", "WithdrawingBalance", "CreatedAt", "UpdatedAt")
            VALUES ({Guid.NewGuid()}, {userId}, {studentProfileId}, 0, 0, 0, {now}, {now})
            ON CONFLICT ("UserId") DO NOTHING
            """,
            cancellationToken);

    private async Task<Wallet> EnsureNonPostgresWalletAsync(
        Guid studentProfileId,
        Guid userId,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var existing = await _context.Wallets
            .FirstOrDefaultAsync(w => w.UserId == userId || w.StudentProfileId == studentProfileId, cancellationToken);

        if (existing != null)
        {
            if (existing.UserId != userId ||
                (existing.StudentProfileId.HasValue && existing.StudentProfileId.Value != studentProfileId))
            {
                throw new InvalidOperationException(
                    $"Wallet '{existing.Id}' does not match StudentProfile '{studentProfileId}' (User '{userId}').");
            }

            if (existing.StudentProfileId is null)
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
