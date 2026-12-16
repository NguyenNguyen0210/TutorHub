using MediatR;
using Microsoft.EntityFrameworkCore;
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
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Wallets.GetAdminWithdrawals;

public record AdminWithdrawalSummaryDto(int PendingCount, int ProcessingCount, int TotalCount);
public record GetAdminWithdrawalSummaryQuery : IRequest<AdminWithdrawalSummaryDto>;

public class GetAdminWithdrawalSummaryQueryHandler(IAppDbContext context) : IRequestHandler<GetAdminWithdrawalSummaryQuery, AdminWithdrawalSummaryDto>
{
    public async Task<AdminWithdrawalSummaryDto> Handle(GetAdminWithdrawalSummaryQuery request, CancellationToken cancellationToken)
    {
        return await context.Withdrawals.AsNoTracking().Where(w => w.Wallet.User.Role == UserRole.Tutor)
            .GroupBy(w => 1).Select(group => new AdminWithdrawalSummaryDto(
                group.Count(w => w.Status == WithdrawalStatus.Pending),
                group.Count(w => w.Status == WithdrawalStatus.Processing), group.Count()))
            .SingleOrDefaultAsync(cancellationToken) ?? new(0, 0, 0);
    }
}
