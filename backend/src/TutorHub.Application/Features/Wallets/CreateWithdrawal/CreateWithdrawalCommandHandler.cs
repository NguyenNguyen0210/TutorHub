using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Common.Notifications;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.Wallets.DTOs;
using TutorHub.Application.Options;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Wallets.CreateWithdrawal;

public class CreateWithdrawalCommandHandler : IRequestHandler<CreateWithdrawalCommand, WithdrawalDto>
{
    private readonly NotificationService _notifications;
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly ICurrentUserService _currentUserService;
    private readonly WithdrawalOptions _withdrawalOptions;
    private readonly ITransactionLock _transactionLock;

    public CreateWithdrawalCommandHandler(
        NotificationService notifications,
        IAppDbContext context,
        IClock clock,
        ICurrentUserService currentUserService,
        IOptions<WithdrawalOptions> withdrawalOptions,
        ITransactionLock transactionLock)
    {
        _notifications = notifications;
        _context = context;
        _clock = clock;
        _currentUserService = currentUserService;
        _withdrawalOptions = withdrawalOptions.Value;
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
    }

    public async Task<WithdrawalDto> Handle(CreateWithdrawalCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        if (request.Amount < _withdrawalOptions.MinAmount)
        {
            throw new BadRequestException($"Withdrawal amount must be at least {_withdrawalOptions.MinAmount:N0} VND.");
        }

        await using var tx = await _transactionLock.BeginTransactionAsync(_context, cancellationToken);
        try
        {
            var user = await _context.Users
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);

            if (user == null)
            {
                throw new UnauthorizedException("User not found.");
            }

            // Validate account status - suspended/banned users cannot withdraw funds
            if (user.Status != AccountStatus.Active)
            {
                throw new ForbiddenException($"Cannot request withdrawal while account is '{user.Status}'. Please contact support.");
            }

            var tutor = await _context.TutorProfiles
                .AsNoTracking()
                .FirstOrDefaultAsync(t => t.UserId == userId, cancellationToken);

            // Payout destination resolution: explicit request values take precedence over tutor profile defaults
            string bankName;
            string? bankCode;
            string accountNumber;
            string accountHolderName;

            if (!string.IsNullOrWhiteSpace(request.BankName) &&
                !string.IsNullOrWhiteSpace(request.AccountNumber) &&
                !string.IsNullOrWhiteSpace(request.AccountHolderName))
            {
                bankName = request.BankName.Trim();
                bankCode = string.IsNullOrWhiteSpace(request.BankCode) ? null : request.BankCode.Trim().ToUpperInvariant();
                accountNumber = request.AccountNumber.Trim();
                accountHolderName = request.AccountHolderName.Trim().ToUpperInvariant();
            }
            else if (tutor != null &&
                     !string.IsNullOrWhiteSpace(tutor.BankName) &&
                     !string.IsNullOrWhiteSpace(tutor.AccountNumber) &&
                     !string.IsNullOrWhiteSpace(tutor.AccountHolderName))
            {
                bankName = tutor.BankName.Trim();
                bankCode = string.IsNullOrWhiteSpace(tutor.BankCode) ? null : tutor.BankCode.Trim().ToUpperInvariant();
                accountNumber = tutor.AccountNumber.Trim();
                accountHolderName = tutor.AccountHolderName.Trim().ToUpperInvariant();
            }
            else
            {
                throw new BadRequestException("Payout destination details are incomplete. Either supply all destination fields or configure your default payout account.");
            }

            // Direct indexed row lock on Wallets by UserId (IX_Wallets_UserId)
            await _transactionLock.LockRowAsync(
                _context,
                $"SELECT 1 FROM \"Wallets\" WHERE \"UserId\" = {userId} FOR UPDATE",
                cancellationToken);

            var wallet = await _context.Wallets
                .FirstOrDefaultAsync(w => w.UserId == userId, cancellationToken);

            if (wallet == null)
            {
                throw new BadRequestException("Wallet not found.");
            }

            var now = _clock.UtcNow;

            // Create pending withdrawal with immutable bank snapshot
            var withdrawal = new Withdrawal
            {
                Id = Guid.NewGuid(),
                WalletId = wallet.Id,
                Amount = request.Amount,
                BankName = bankName,
                BankCode = bankCode,
                AccountNumber = accountNumber,
                AccountHolderName = accountHolderName,
                Note = request.Note?.Trim(),
                RequestedAt = now
            };

            WalletTransaction ledgerEntry;
            try
            {
                ledgerEntry = wallet.HoldForWithdrawal(
                    request.Amount,
                    now,
                    new WalletLedgerEntry(
                        WalletTransactionType.WithdrawalDebit,
                        ReferenceType: "Withdrawal",
                        ReferenceId: withdrawal.Id,
                        Description: $"Withdrawal request for {request.Amount:N0} VND to {bankName} - {accountNumber}",
                        CreatedByUserId: user.Id,
                        WithdrawalId: withdrawal.Id));
            }
            catch (InvalidOperationException ex)
            {
                throw new BadRequestException(ex.Message);
            }
            catch (ArgumentException ex)
            {
                throw new BadRequestException(ex.Message);
            }

            _context.Withdrawals.Add(withdrawal);
            _context.WalletTransactions.Add(ledgerEntry);

            var messages = await _notifications.CreateAsync(new WithdrawalRequestedNotice(
                withdrawal.Id,
                tutor?.Id ?? Guid.Empty,
                user.Id,
                new MoneyDto(withdrawal.Amount)), cancellationToken);

            if (_context.CurrentRequest is { } intent) intent.ResultId = withdrawal.Id;
            await _context.SaveChangesAsync(cancellationToken);
            if (tx is not null) await tx.CommitAsync(cancellationToken);
            await _notifications.SendAsync(messages, cancellationToken);

            return new WithdrawalDto(
                Id: withdrawal.Id,
                WalletId: wallet.Id,
                TutorProfileId: tutor?.Id,
                TutorName: user.FullName,
                TutorEmail: user.Email,
                Amount: withdrawal.Amount,
                Status: withdrawal.Status,
                BankName: withdrawal.BankName,
                BankCode: withdrawal.BankCode,
                AccountNumber: withdrawal.AccountNumber,
                AccountHolderName: withdrawal.AccountHolderName,
                Note: withdrawal.Note,
                RequestedAt: withdrawal.RequestedAt,
                ProcessingStartedAt: withdrawal.ProcessingStartedAt,
                ProcessingStartedByAdminId: withdrawal.ProcessingStartedByAdminId,
                ProcessingStartedByAdminName: null,
                ProcessedAt: withdrawal.ProcessedAt,
                ProcessedByAdminId: withdrawal.ProcessedByAdminId,
                ProcessedByAdminName: null,
                FailureReason: withdrawal.FailureReason
            );
        }
        catch
        {
            if (tx is not null) await tx.RollbackAsync(cancellationToken);
            throw;
        }
    }
}
