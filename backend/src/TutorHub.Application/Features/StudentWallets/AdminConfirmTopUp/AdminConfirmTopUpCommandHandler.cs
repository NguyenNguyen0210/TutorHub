using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.StudentWallets.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.StudentWallets.AdminConfirmTopUp;

public class AdminConfirmTopUpCommandHandler : IRequestHandler<AdminConfirmTopUpCommand, TopUpRequestDto>
{
    private readonly NotificationService _notifications;
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IClock _clock;
    private readonly IAuditLogService _auditLogService;

    public AdminConfirmTopUpCommandHandler(
        NotificationService notifications,
        IAppDbContext context,
        ICurrentUserService currentUserService,
        IClock clock,
        IAuditLogService auditLogService)
    {
        _notifications = notifications;
        _context = context;
        _currentUserService = currentUserService;
        _clock = clock;
        _auditLogService = auditLogService;
    }

    public async Task<TopUpRequestDto> Handle(AdminConfirmTopUpCommand request, CancellationToken cancellationToken)
    {
        var adminId = _currentUserService.UserIdOrThrow();

        var topUp = await _context.TopUpRequests
            .FirstOrDefaultAsync(r => r.Id == request.TopUpRequestId, cancellationToken);

        if (topUp == null)
        {
            throw new NotFoundException(nameof(TopUpRequest), request.TopUpRequestId);
        }

        // Idempotency check: if already confirmed, do not credit twice
        if (topUp.Status == TopUpRequestStatus.Confirmed)
        {
            return MapToDto(topUp);
        }

        if (topUp.Status == TopUpRequestStatus.Rejected)
        {
            throw new BadRequestException("Cannot confirm an already rejected top-up request.");
        }
        if (topUp.IsGatewayTopUp)
            throw new BadRequestException("Giao dịch VNPAY chỉ được ghi có sau khi cổng thanh toán xác thực thành công.");
        if (string.IsNullOrWhiteSpace(request.AdminNote) || request.AdminNote.Trim().Length < 10 || request.AdminNote.Length > 500)
            throw new BadRequestException("Vui lòng nhập ghi chú đối soát từ 10 đến 500 ký tự.");

        var wallet = await _context.Wallets
            .FirstOrDefaultAsync(w => w.Id == topUp.WalletId, cancellationToken);

        if (wallet == null)
        {
            throw new NotFoundException(nameof(Wallet), topUp.WalletId);
        }
        topUp.Wallet = wallet;
        if (!await _context.StudentProfiles.AnyAsync(s => s.Id == wallet.StudentProfileId && s.User.Role == UserRole.Student, cancellationToken))
            throw new BadRequestException("Yêu cầu này không thuộc ví học viên.");

        var now = _clock.UtcNow;
        var trimmedNote = request.AdminNote.Trim();
        var balanceBefore = wallet.AvailableBalance;

        var ledgerEntry = wallet.CreditAvailable(
            topUp.Amount,
            now,
            new WalletLedgerEntry(
                WalletTransactionType.TopUpCredit,
                ReferenceType: "TopUpRequest",
                ReferenceId: topUp.Id,
                Description: $"Xác nhận nạp tiền: {topUp.TransferReference}",
                Reason: trimmedNote,
                CreatedByUserId: adminId));

        _context.WalletTransactions.Add(ledgerEntry);
        topUp.Confirm(adminId, now, trimmedNote);

        await _auditLogService.LogAsync(
            action: "TOPUP_CONFIRMED",
            entityName: nameof(TopUpRequest),
            entityId: topUp.Id.ToString(),
            userId: adminId,
            oldValues: new { Status = TopUpRequestStatus.Pending.ToString(), AvailableBalance = balanceBefore },
            newValues: new { Status = topUp.Status.ToString(), AvailableBalance = wallet.AvailableBalance, topUp.Amount, topUp.TransferReference, AdminNote = trimmedNote },
            cancellationToken: cancellationToken);

        var messages = await _notifications.CreateAsync(new StudentTopUpConfirmedNotice(
            topUp.Id,
            topUp.Wallet.StudentProfileId ?? Guid.Empty,
            topUp.Wallet.UserId != Guid.Empty ? topUp.Wallet.UserId : (topUp.Wallet.StudentProfile?.UserId ?? Guid.Empty),
            new MoneyDto(topUp.Amount, "VND"),
            adminId) { OccurredAt = now }, cancellationToken);

        await _context.SaveChangesAsync(cancellationToken);
        await _notifications.SendAsync(messages, cancellationToken);

        return MapToDto(topUp);
    }

    private static TopUpRequestDto MapToDto(TopUpRequest topUp) => new()
    {
        Id = topUp.Id,
        StudentWalletId = topUp.WalletId,
        Amount = topUp.Amount,
        TransferReference = topUp.TransferReference,
        Status = topUp.Status,
        RequestedAt = topUp.RequestedAt,
        ProcessedAt = topUp.ProcessedAt,
        RejectionReason = topUp.RejectionReason,
        AdminNote = topUp.AdminNote
    };
}
