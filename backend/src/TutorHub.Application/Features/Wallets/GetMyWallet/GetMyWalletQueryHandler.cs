using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Features.Wallets.DTOs;
using TutorHub.Application.Options;

namespace TutorHub.Application.Features.Wallets.GetMyWallet;

public class GetMyWalletQueryHandler : IRequestHandler<GetMyWalletQuery, WalletDto>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly WithdrawalOptions _withdrawalOptions;

    public GetMyWalletQueryHandler(
        IAppDbContext context,
        ICurrentUserService currentUserService,
        IOptions<WithdrawalOptions>? withdrawalOptions = null)
    {
        _context = context;
        _currentUserService = currentUserService;
        _withdrawalOptions = withdrawalOptions?.Value ?? new WithdrawalOptions();
    }

    public async Task<WalletDto> Handle(GetMyWalletQuery request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();

        var wallet = await _context.Wallets
            .AsNoTracking()
            .Where(w => w.UserId == userId)
            .Select(w => new WalletDto(
                w.Id,
                w.TutorProfileId,
                w.PendingBalance,
                w.AvailableBalance,
                w.AvailableBalance,
                w.WithdrawingBalance,
                w.PendingBalance + w.AvailableBalance + w.WithdrawingBalance,
                w.UpdatedAt
            )
            {
                UserId = w.UserId,
                StudentProfileId = w.StudentProfileId,
                MinWithdrawalAmount = _withdrawalOptions.MinAmount
            })
            .FirstOrDefaultAsync(cancellationToken);

        // A missing wallet is a legitimate zero-balance state; read path never inserts a row.
        return wallet ?? new WalletDto(
            Id: Guid.Empty,
            TutorProfileId: null,
            PendingBalance: 0m,
            AvailableBalance: 0m,
            WithdrawableBalance: 0m,
            PendingWithdrawal: 0m,
            TotalBalance: 0m,
            UpdatedAt: DateTime.MinValue
        )
        {
            UserId = userId,
            StudentProfileId = null,
            MinWithdrawalAmount = _withdrawalOptions.MinAmount
        };
    }
}
