using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Payments;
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

    public CreateVnPayTopUpCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUserService,
        IPaymentGateway paymentGateway,
        IClock clock,
        IStudentWalletService studentWalletService)
    {
        _context = context;
        _currentUserService = currentUserService;
        _paymentGateway = paymentGateway;
        _clock = clock;
        _studentWalletService = studentWalletService;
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

        // Creating a Pending top-up does not touch wallet balances; resolve/provision only WalletId
        // without acquiring a FOR UPDATE lock on the wallet row.
        var now = _clock.UtcNow;
        var walletId = await _studentWalletService.EnsureWalletIdAsync(studentProfile.Id, now, cancellationToken);

        // Unique merchant reference with TOPUP prefix recognized by VNPay IPN / Return
        var merchantRef = $"TOPUP{now:yyMMddHHmmss}{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
        var expireAt = now.AddMinutes(15);

        var topUpRequest = new TopUpRequest
        {
            Id = Guid.NewGuid(),
            WalletId = walletId,
            Amount = request.Amount,
            TransferReference = merchantRef,
            RequestedAt = now,
            AdminNote = "Initiated via VNPay Gateway"
        };

        _context.TopUpRequests.Add(topUpRequest);
        if (_context.CurrentRequest is { } intent) intent.ResultId = topUpRequest.Id;
        await _context.SaveChangesAsync(cancellationToken);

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
