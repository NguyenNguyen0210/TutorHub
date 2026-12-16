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
using TutorHub.Application.Features.StudentWallets.DTOs;

namespace TutorHub.Application.Features.StudentWallets.AdminGetStudentWithdrawals;

public class AdminGetStudentWithdrawalsQueryHandler
    : IRequestHandler<AdminGetStudentWithdrawalsQuery, PagedResult<StudentWithdrawalDto>>
{
    private readonly IAppDbContext _context;

    public AdminGetStudentWithdrawalsQueryHandler(IAppDbContext context)
    {
        _context = context;
    }

    public async Task<PagedResult<StudentWithdrawalDto>> Handle(
        AdminGetStudentWithdrawalsQuery request,
        CancellationToken cancellationToken)
    {
        var pageNumber = request.PageNumber < 1 ? 1 : request.PageNumber;
        var pageSize = request.PageSize < 1 ? 20 : (request.PageSize > 100 ? 100 : request.PageSize);

        var query = _context.Withdrawals
            .AsNoTracking()
            .Where(w => w.Wallet.StudentProfile != null && w.Wallet.StudentProfile.User.Role == TutorHub.Domain.Enums.UserRole.Student)
            .Include(w => w.Wallet)
                .ThenInclude(w => w.User)
            .AsQueryable();

        if (request.Status.HasValue)
        {
            query = query.Where(w => w.Status == request.Status.Value);
        }
        if (request.RecordId.HasValue) query = query.Where(w => w.Id == request.RecordId);

        var totalCount = await query.CountAsync(cancellationToken);

        var items = await query
            .OrderByDescending(w => w.RequestedAt)
            .ThenByDescending(w => w.Id)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .Select(w => new StudentWithdrawalDto
            {
                Id = w.Id,
                StudentWalletId = w.WalletId,
                Amount = w.Amount,
                Status = w.Status,
                BankName = w.BankName,
                BankCode = w.BankCode,
                AccountNumber = w.AccountNumber,
                AccountHolderName = w.AccountHolderName,
                Note = w.Note,
                RequestedAt = w.RequestedAt,
                ProcessedAt = w.ProcessedAt,
                FailureReason = w.FailureReason,
                StudentName = w.Wallet.User != null ? w.Wallet.User.FullName : (w.Wallet.StudentProfile != null && w.Wallet.StudentProfile.User != null ? w.Wallet.StudentProfile.User.FullName : null),
                StudentEmail = w.Wallet.User != null ? w.Wallet.User.Email : (w.Wallet.StudentProfile != null && w.Wallet.StudentProfile.User != null ? w.Wallet.StudentProfile.User.Email : null)
            })
            .ToListAsync(cancellationToken);

        return new PagedResult<StudentWithdrawalDto>(
            items,
            totalCount,
            pageNumber,
            pageSize
        );
    }
}
