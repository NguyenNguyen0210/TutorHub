using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.Wallets.DTOs;

namespace TutorHub.Application.Features.Wallets.GetWalletStatement;

public class GetWalletStatementQueryHandler : IRequestHandler<GetWalletStatementQuery, PagedResult<WalletTransactionDto>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public GetWalletStatementQueryHandler(IAppDbContext context, ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<PagedResult<WalletTransactionDto>> Handle(GetWalletStatementQuery request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();
        var pageNumber = request.PageNumber < 1 ? 1 : request.PageNumber;
        var pageSize = request.PageSize < 1 ? 20 : Math.Min(request.PageSize, 100);

        var walletId = await _context.Wallets
            .AsNoTracking()
            .Where(w => w.UserId == userId)
            .Select(w => (Guid?)w.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (!walletId.HasValue)
        {
            return new PagedResult<WalletTransactionDto>(
                Array.Empty<WalletTransactionDto>(),
                0,
                pageNumber,
                pageSize);
        }

        var baseQuery = _context.WalletTransactions
            .AsNoTracking()
            .Where(t => t.WalletId == walletId.Value);

        if (request.RecordId.HasValue)
        {
            baseQuery = baseQuery.Where(t => t.Id == request.RecordId.Value);
        }

        var projected = baseQuery
            .OrderByDescending(t => t.CreatedAt)
            .ThenByDescending(t => t.Id)
            .Select(t => new WalletTransactionDto(
                t.Id,
                t.WalletId,
                t.WithdrawalId,
                t.Type,
                t.Amount,
                t.BalanceAfter,
                t.Description,
                t.CreatedAt
            )
            {
                Direction = t.Direction,
                BalanceBefore = t.BalanceBefore,
                ReferenceType = t.ReferenceType,
                ReferenceId = t.ReferenceId
            });

        return await PagedResult<WalletTransactionDto>.CreateAsync(
            projected,
            pageNumber,
            pageSize,
            cancellationToken);
    }
}
