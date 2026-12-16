using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Exceptions;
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
using TutorHub.Application.Features.Wallets.DTOs;

namespace TutorHub.Application.Features.Wallets.PayoutAccount.UpdatePayoutAccount;

public class UpdatePayoutAccountCommandHandler : IRequestHandler<UpdatePayoutAccountCommand, TutorPayoutAccountDto>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public UpdatePayoutAccountCommandHandler(IAppDbContext context, ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<TutorPayoutAccountDto> Handle(UpdatePayoutAccountCommand request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        var tutor = await _context.TutorProfiles
            .FirstOrDefaultAsync(t => t.UserId == userId, cancellationToken);

        if (tutor == null)
        {
            throw new ForbiddenException("Only registered tutors can update payout destination details.");
        }

        tutor.SetPayoutAccount(
            bankName: request.BankName,
            accountNumber: request.AccountNumber,
            accountHolderName: request.AccountHolderName,
            bankCode: request.BankCode
        );

        await _context.SaveChangesAsync(cancellationToken);

        return new TutorPayoutAccountDto(
            BankName: tutor.BankName,
            BankCode: tutor.BankCode,
            AccountNumber: tutor.AccountNumber,
            AccountHolderName: tutor.AccountHolderName
        );
    }
}
