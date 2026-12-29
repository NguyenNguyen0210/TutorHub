using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Features.StudentWallets.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.StudentWallets.AdminAdjustWallet;

public class AdminAdjustStudentWalletCommandHandler : IRequestHandler<AdminAdjustStudentWalletCommand, StudentWalletDto>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IClock _clock;

    public AdminAdjustStudentWalletCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUserService,
        IClock clock)
    {
        _context = context;
        _currentUserService = currentUserService;
        _clock = clock;
    }

    public async Task<StudentWalletDto> Handle(AdminAdjustStudentWalletCommand request, CancellationToken cancellationToken)
    {
        var adminId = _currentUserService.UserIdOrThrow();

        var wallet = await _context.Wallets
            .FirstOrDefaultAsync(w => w.Id == request.StudentWalletId, cancellationToken);

        if (wallet == null)
        {
            throw new NotFoundException(nameof(Wallet), request.StudentWalletId);
        }

        var now = _clock.UtcNow;
        var balanceBefore = wallet.AvailableBalance;
        var isStudentWallet = await _context.StudentProfiles.AnyAsync(s => s.Id == wallet.StudentProfileId
            && s.User.Role == UserRole.Student, cancellationToken);
        if (!isStudentWallet) throw new BadRequestException("Ví này không thuộc học viên.");
        if (request.ExpectedAvailableBalance.HasValue && request.ExpectedAvailableBalance != balanceBefore)
            throw new ConflictException("Số dư đã thay đổi. Vui lòng kiểm tra lại ví trước khi xác nhận.");

        var trimmedReason = request.Reason.Trim();
        var ledgerMeta = new WalletLedgerEntry(
            request.Direction == FinancialDirection.Credit
                ? WalletTransactionType.AdjustmentCredit
                : WalletTransactionType.AdjustmentDebit,
            ReferenceType: "ManualAdjustment",
            ReferenceId: request.ReferenceId,
            Description: $"Admin điều chỉnh số dư: {trimmedReason}",
            Reason: trimmedReason,
            CreatedByUserId: adminId);

        // Domain InvalidOperationException (e.g. debit > AvailableBalance) is mapped to 409 Conflict by GlobalExceptionHandler.
        var ledger = request.Direction == FinancialDirection.Credit
            ? wallet.CreditAvailable(request.Amount, now, ledgerMeta)
            : wallet.DebitAvailable(request.Amount, now, ledgerMeta);

        var balanceAfter = ledger.BalanceAfter;

        _context.WalletTransactions.Add(ledger);
        _context.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(),
            UserId = adminId,
            Action = "STUDENT_WALLET_ADJUSTED",
            EntityName = "Wallet",
            EntityId = wallet.Id.ToString(),
            CorrelationId = ledger.Id.ToString(),
            CreatedAt = now,
            OldValuesJson = JsonSerializer.Serialize(new { AvailableBalance = balanceBefore }),
            NewValuesJson = JsonSerializer.Serialize(new { AvailableBalance = balanceAfter, request.Amount, request.Direction, request.Reason, request.ReferenceId, LedgerId = ledger.Id })
        });

        await _context.SaveChangesAsync(cancellationToken);

        return new StudentWalletDto
        {
            Id = wallet.Id,
            StudentProfileId = wallet.StudentProfileId,
            AvailableBalance = wallet.AvailableBalance,
            WithdrawingBalance = wallet.WithdrawingBalance,
            TotalBalance = wallet.TotalBalance,
            UpdatedAt = wallet.UpdatedAt
        };
    }
}
