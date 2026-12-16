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
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.Wallets.DTOs;
using TutorHub.Domain.Enums;
using TutorHub.Application.Common.Search;

namespace TutorHub.Application.Features.Wallets.GetAdminWithdrawals;

public class GetAdminWithdrawalsQueryHandler : IRequestHandler<GetAdminWithdrawalsQuery, PagedResult<WithdrawalDto>>
{
    private readonly IAppDbContext _context;

    public GetAdminWithdrawalsQueryHandler(IAppDbContext context)
    {
        _context = context;
    }

    public async Task<PagedResult<WithdrawalDto>> Handle(GetAdminWithdrawalsQuery request, CancellationToken cancellationToken)
    {
        var query = _context.Withdrawals
            .AsNoTracking()
            .Where(w => w.Wallet.User.Role == UserRole.Tutor)
            .Include(w => w.Wallet).ThenInclude(wall => wall.User)
            .Include(w => w.ProcessingStartedByAdmin)
            .Include(w => w.ProcessedByAdmin)
            .AsQueryable();

        if (request.Status.HasValue)
        {
            query = query.Where(w => w.Status == request.Status.Value);
        }
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var pattern = "%" + VietnameseSearch.EscapeLikePattern(VietnameseSearch.NormalizeTerm(request.Search.Trim())) + "%";
            var id = Guid.TryParse(request.Search.Trim(), out var parsed) ? parsed : Guid.Empty;
            query = query.Where(w => w.Id == id
                || EF.Functions.Like(VietnameseSearch.UnaccentImmutable(w.Wallet.User.FullName)!.ToLower(), pattern, @"\")
                || EF.Functions.Like(w.Wallet.User.Email.ToLower(), pattern, @"\")
                || EF.Functions.Like(VietnameseSearch.UnaccentImmutable(w.BankName)!.ToLower(), pattern, @"\")
                || EF.Functions.Like(VietnameseSearch.UnaccentImmutable(w.AccountHolderName)!.ToLower(), pattern, @"\")
                || EF.Functions.Like(w.AccountNumber, pattern, @"\"));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var pageNumber = request.PageNumber < 1 ? 1 : request.PageNumber;
        var pageSize = request.PageSize < 1 ? 10 : (request.PageSize > 50 ? 50 : request.PageSize);

        var items = await query
            .OrderByDescending(w => w.RequestedAt)
            .ThenByDescending(w => w.Id)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .Select(w => new WithdrawalDto(
                w.Id,
                w.WalletId,
                w.Wallet.TutorProfileId,
                w.Wallet.User != null ? w.Wallet.User.FullName : (w.Wallet.TutorProfile != null && w.Wallet.TutorProfile.User != null ? w.Wallet.TutorProfile.User.FullName : string.Empty),
                w.Wallet.User != null ? w.Wallet.User.Email : (w.Wallet.TutorProfile != null && w.Wallet.TutorProfile.User != null ? w.Wallet.TutorProfile.User.Email : string.Empty),
                w.Amount,
                w.Status,
                w.BankName,
                w.BankCode,
                w.AccountNumber,
                w.AccountHolderName,
                w.Note,
                w.RequestedAt,
                w.ProcessingStartedAt,
                w.ProcessingStartedByAdminId,
                w.ProcessingStartedByAdmin != null ? w.ProcessingStartedByAdmin.FullName : null,
                w.ProcessedAt,
                w.ProcessedByAdminId,
                w.ProcessedByAdmin != null ? w.ProcessedByAdmin.FullName : null,
                w.FailureReason
            ) { TutorAvatarUrl = w.Wallet.User != null ? w.Wallet.User.AvatarUrl : null })
            .ToListAsync(cancellationToken);

        return new PagedResult<WithdrawalDto>(
            items,
            totalCount,
            pageNumber,
            pageSize
        );
    }
}
