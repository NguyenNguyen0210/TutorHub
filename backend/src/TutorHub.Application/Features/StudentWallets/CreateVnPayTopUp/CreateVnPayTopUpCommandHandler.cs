using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.StudentWallets.DTOs;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.StudentWallets.CreateVnPayTopUp;

public class CreateVnPayTopUpCommandHandler : IRequestHandler<CreateVnPayTopUpCommand, VnPayTopUpRedirectDto>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IPaymentGateway _paymentGateway;
    private readonly IClock _clock;
    private readonly IStudentWalletService _studentWalletService;
    private readonly ITransactionLock _transactionLock;

    public CreateVnPayTopUpCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUserService,
        IPaymentGateway paymentGateway,
        IClock clock,
        IStudentWalletService studentWalletService,
        ITransactionLock transactionLock)
    {
        _context = context;
        _currentUserService = currentUserService;
        _paymentGateway = paymentGateway;
        _clock = clock;
        _studentWalletService = studentWalletService;
        _transactionLock = transactionLock ?? throw new ArgumentNullException(nameof(transactionLock));
    }

    public async Task<VnPayTopUpRedirectDto> Handle(CreateVnPayTopUpCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        var studentProfile = await _context.StudentProfiles
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.UserId == userId, cancellationToken);

        if (studentProfile == null)
        {
            throw new ForbiddenException("Only registered students can request a wallet top-up.");
        }

        TopUpRequest topUpRequest;
        DateTime now;
        DateTime expireAt;
        string merchantRef;

        await using var tx = await _transactionLock.BeginTransactionAsync(_context, cancellationToken);
        try
        {
            now = _clock.UtcNow;
            var wallet = await _studentWalletService.GetOrCreateWalletAsync(studentProfile.Id, now, cancellationToken);

            // Unique merchant reference with TOPUP prefix recognized by VNPay IPN / Return
            merchantRef = $"TOPUP{now:yyMMddHHmmss}{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
            expireAt = now.AddMinutes(15);

            topUpRequest = new TopUpRequest
            {
                Id = Guid.NewGuid(),
                WalletId = wallet.Id,
                Amount = request.Amount,
                TransferReference = merchantRef,
                RequestedAt = now,
                AdminNote = "Initiated via VNPay Gateway"
            };

            _context.TopUpRequests.Add(topUpRequest);
            await _context.SaveChangesAsync(cancellationToken);
            if (tx is not null) await tx.CommitAsync(cancellationToken);
        }
        catch
        {
            if (tx is not null) await tx.RollbackAsync(cancellationToken);
            throw;
        }

        // Build VNPay redirect URL
        var clientIp = !string.IsNullOrWhiteSpace(request.IpAddress) ? request.IpAddress : "127.0.0.1";
        var paymentReq = new PaymentRedirectRequest(
            MerchantReference: merchantRef,
            Amount: request.Amount,
            OrderInfo: $"Nap tien vi TutorHub {merchantRef}",
            IpAddress: clientIp,
            CreatedAt: now,
            ExpireAt: expireAt
        );

        var paymentUrl = _paymentGateway.CreateRedirect(paymentReq);

        return new VnPayTopUpRedirectDto(
            TopUpRequestId: topUpRequest.Id,
            PaymentUrl: paymentUrl,
            MerchantReference: merchantRef,
            Amount: request.Amount,
            ExpireAt: expireAt
        );
    }
}
