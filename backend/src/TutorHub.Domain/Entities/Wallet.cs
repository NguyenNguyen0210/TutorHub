using TutorHub.Domain.Enums;

namespace TutorHub.Domain.Entities;

public sealed record WalletLedgerEntry(
    WalletTransactionType Type,
    string? ReferenceType = null,
    Guid? ReferenceId = null,
    string? Description = null,
    string? Reason = null,
    Guid? CreatedByUserId = null,
    Guid? WithdrawalId = null,
    Guid? DisputeId = null);

public class Wallet
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }
    public User User { get; set; } = default!;

    public Guid? TutorProfileId { get; set; }
    public TutorProfile? TutorProfile { get; set; }

    public Guid? StudentProfileId { get; set; }
    public StudentProfile? StudentProfile { get; set; }

    // 3-Bucket Balance Model
    public decimal AvailableBalance { get; private set; }
    public decimal PendingBalance { get; private set; }
    public decimal WithdrawingBalance { get; private set; }

    public decimal TotalBalance => AvailableBalance + PendingBalance + WithdrawingBalance;
    public decimal WithdrawableBalance => AvailableBalance;

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public void CreditAvailable(decimal amount, DateTime now)
    {
        if (amount <= 0)
            throw new ArgumentException("Credit amount must be positive.", nameof(amount));

        AvailableBalance += amount;
        UpdatedAt = now;
    }

    public void DebitAvailable(decimal amount, DateTime now)
    {
        if (amount <= 0)
            throw new ArgumentException("Debit amount must be positive.", nameof(amount));

        if (AvailableBalance < amount)
            throw new InvalidOperationException($"Insufficient wallet balance. Available: {AvailableBalance:N0} VND, Required: {amount:N0} VND.");

        AvailableBalance -= amount;
        UpdatedAt = now;
    }

    public void CreditPending(decimal amount, DateTime now)
    {
        if (amount <= 0)
            throw new ArgumentException("Credit amount must be positive.", nameof(amount));

        PendingBalance += amount;
        UpdatedAt = now;
    }

    public void DebitPending(decimal amount, DateTime now)
    {
        if (amount <= 0)
            throw new ArgumentException("Debit amount must be positive.", nameof(amount));

        if (PendingBalance < amount)
            throw new InvalidOperationException("Pending escrow balance is insufficient.");

        PendingBalance -= amount;
        UpdatedAt = now;
    }

    public void TransferPendingToAvailable(decimal gross, decimal net, DateTime now)
    {
        DebitPending(gross, now);
        CreditAvailable(net, now);
    }

    public void HoldForWithdrawal(decimal amount, DateTime now)
    {
        DebitAvailable(amount, now);
        WithdrawingBalance += amount;
        UpdatedAt = now;
    }

    public void CompleteWithdrawal(decimal amount, DateTime now)
    {
        if (amount <= 0)
            throw new ArgumentException("Complete withdrawal amount must be positive.", nameof(amount));

        if (WithdrawingBalance < amount)
            throw new InvalidOperationException("Withdrawing balance is insufficient to complete withdrawal.");

        WithdrawingBalance -= amount;
        UpdatedAt = now;
    }

    public void ReleaseWithdrawal(decimal amount, DateTime now)
    {
        if (amount <= 0)
            throw new ArgumentException("Release withdrawal amount must be positive.", nameof(amount));

        if (WithdrawingBalance < amount)
            throw new InvalidOperationException("Cannot release more than currently withdrawing balance.");

        WithdrawingBalance -= amount;
        AvailableBalance += amount;
        UpdatedAt = now;
    }

    public WalletTransaction CreditAvailable(decimal amount, DateTime now, WalletLedgerEntry ledger)
    {
        var before = AvailableBalance;
        CreditAvailable(amount, now);
        return AppendLedgerEntry(ledger, FinancialDirection.Credit, amount, before, AvailableBalance, now);
    }

    public WalletTransaction DebitAvailable(decimal amount, DateTime now, WalletLedgerEntry ledger)
    {
        var before = AvailableBalance;
        DebitAvailable(amount, now);
        return AppendLedgerEntry(ledger, FinancialDirection.Debit, amount, before, AvailableBalance, now);
    }

    public WalletTransaction CreditPending(decimal amount, DateTime now, WalletLedgerEntry ledger)
    {
        var before = PendingBalance;
        CreditPending(amount, now);
        return AppendLedgerEntry(ledger, FinancialDirection.Credit, amount, before, PendingBalance, now);
    }

    public WalletTransaction DebitPending(decimal amount, DateTime now, WalletLedgerEntry ledger)
    {
        var before = PendingBalance;
        DebitPending(amount, now);
        return AppendLedgerEntry(ledger, FinancialDirection.Debit, amount, before, PendingBalance, now);
    }

    public WalletTransaction HoldForWithdrawal(decimal amount, DateTime now, WalletLedgerEntry ledger)
    {
        var before = AvailableBalance;
        HoldForWithdrawal(amount, now);
        return AppendLedgerEntry(ledger, FinancialDirection.Debit, amount, before, AvailableBalance, now);
    }

    public WalletTransaction CompleteWithdrawal(decimal amount, DateTime now, WalletLedgerEntry ledger)
    {
        var before = WithdrawingBalance;
        CompleteWithdrawal(amount, now);
        return AppendLedgerEntry(ledger, FinancialDirection.Debit, amount, before, WithdrawingBalance, now);
    }

    public WalletTransaction ReleaseWithdrawal(decimal amount, DateTime now, WalletLedgerEntry ledger)
    {
        var before = AvailableBalance;
        ReleaseWithdrawal(amount, now);
        return AppendLedgerEntry(ledger, FinancialDirection.Credit, amount, before, AvailableBalance, now);
    }

    private WalletTransaction AppendLedgerEntry(
        WalletLedgerEntry ledger,
        FinancialDirection direction,
        decimal amount,
        decimal balanceBefore,
        decimal balanceAfter,
        DateTime now)
    {
        var entry = new WalletTransaction
        {
            Id = Guid.NewGuid(),
            WalletId = Id,
            WithdrawalId = ledger.WithdrawalId,
            DisputeId = ledger.DisputeId,
            Type = ledger.Type,
            Direction = direction,
            Amount = amount,
            BalanceBefore = balanceBefore,
            BalanceAfter = balanceAfter,
            ReferenceType = ledger.ReferenceType,
            ReferenceId = ledger.ReferenceId,
            Description = ledger.Description,
            Reason = ledger.Reason,
            CreatedByUserId = ledger.CreatedByUserId,
            CreatedAt = now
        };

        return entry;
    }

    // Relationships
    public ICollection<WalletTransaction> WalletTransactions { get; set; } = new List<WalletTransaction>();

    public ICollection<Withdrawal> Withdrawals { get; set; } = new List<Withdrawal>();

    public ICollection<TopUpRequest> TopUpRequests { get; set; } = new List<TopUpRequest>();
}
