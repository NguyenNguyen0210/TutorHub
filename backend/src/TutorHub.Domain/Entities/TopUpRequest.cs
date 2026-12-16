using TutorHub.Domain.Enums;

namespace TutorHub.Domain.Entities;

public class TopUpRequest
{
    public Guid Id { get; set; }

    public Guid WalletId { get; set; }
    public Wallet Wallet { get; set; } = default!;
    public Guid StudentWalletId { get => WalletId; set => WalletId = value; }
    public Wallet StudentWallet { get => Wallet; set => Wallet = value; }

    public decimal Amount { get; set; }
    public string TransferReference { get; set; } = string.Empty;
    public TopUpRequestStatus Status { get; private set; } = TopUpRequestStatus.Pending;

    public DateTime RequestedAt { get; set; }

    public DateTime? ProcessedAt { get; set; }
    public Guid? ProcessedByAdminId { get; set; }
    public User? ProcessedByAdmin { get; set; }

    public string? RejectionReason { get; set; }
    public string? AdminNote { get; set; }

    // Current gateway references are reserved by CreateVnPayTopUp and the IPN router.
    public static bool IsGatewayReference(string? transferReference) =>
        !string.IsNullOrWhiteSpace(transferReference)
        && transferReference.StartsWith("TOPUP", StringComparison.OrdinalIgnoreCase);

    public bool IsGatewayTopUp => IsGatewayReference(TransferReference);

    public void Confirm(Guid adminId, DateTime now, string? note = null)
    {
        if (Status != TopUpRequestStatus.Pending)
        {
            throw new InvalidOperationException($"Cannot confirm top-up request in '{Status}' status. Must be Pending.");
        }

        Status = TopUpRequestStatus.Confirmed;
        ProcessedByAdminId = adminId;
        ProcessedAt = now;
        AdminNote = note;
    }

    public void Reject(Guid adminId, string reason, DateTime now)
    {
        if (Status != TopUpRequestStatus.Pending)
        {
            throw new InvalidOperationException($"Cannot reject top-up request in '{Status}' status. Must be Pending.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("Rejection reason is required.", nameof(reason));
        }

        Status = TopUpRequestStatus.Rejected;
        ProcessedByAdminId = adminId;
        ProcessedAt = now;
        RejectionReason = reason.Trim();
    }

    public void ConfirmViaGateway(string transactionNo, DateTime now)
    {
        if (Status == TopUpRequestStatus.Confirmed)
        {
            return;
        }

        if (Status == TopUpRequestStatus.Rejected && ProcessedByAdminId.HasValue)
        {
            throw new InvalidOperationException(
                "Cannot confirm via gateway a top-up request that was manually rejected by an administrator.");
        }

        if (string.IsNullOrWhiteSpace(transactionNo))
        {
            throw new ArgumentException("Gateway transaction number is required.", nameof(transactionNo));
        }

        Status = TopUpRequestStatus.Confirmed;
        RejectionReason = null;
        ProcessedAt = now;
        AdminNote = $"Auto-approved via VNPay (Txn: {transactionNo.Trim()})";
    }

    public void RejectViaGateway(string reason, DateTime now)
    {
        if (Status != TopUpRequestStatus.Pending)
        {
            return;
        }

        Status = TopUpRequestStatus.Rejected;
        ProcessedAt = now;
        RejectionReason = reason;
        AdminNote = "Auto-rejected via VNPay";
    }
}
