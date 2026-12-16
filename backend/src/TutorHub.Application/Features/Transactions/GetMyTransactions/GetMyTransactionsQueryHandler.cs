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
using TutorHub.Application.Features.Transactions.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Transactions.GetMyTransactions;

public class GetMyTransactionsQueryHandler : IRequestHandler<GetMyTransactionsQuery, PagedResult<UserTransactionDto>>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public GetMyTransactionsQueryHandler(IAppDbContext context, ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<PagedResult<UserTransactionDto>> Handle(GetMyTransactionsQuery request, CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserIdOrThrow();
        var role = _currentUserService.Role;

        var query = _context.Transactions.AsNoTracking();

        // 1. Role-based Identity Filter (Student or Tutor)
        if (role == UserRole.Student)
        {
            query = query.Where(t => t.Booking.StudentProfile.UserId == userId);
        }
        else if (role == UserRole.Tutor)
        {
            query = query.Where(t => t.Booking.TutorProfile.UserId == userId);
        }
        else
        {
            return new PagedResult<UserTransactionDto>(new List<UserTransactionDto>(), 0, request.PageNumber, request.PageSize);
        }

        if (request.Type.HasValue)
            query = query.Where(t => t.Type == request.Type.Value);

        if (request.RecordId.HasValue)
            query = query.Where(t => t.Id == request.RecordId.Value);

        if (request.BookingId.HasValue)
            query = query.Where(t => t.BookingId == request.BookingId.Value);

        // 2. Status Filter
        if (request.Status.HasValue)
        {
            query = query.Where(t => t.Status == request.Status.Value);
        }

        // 3. Half-Open Interval Date Range Filtering
        if (request.FromDate.HasValue)
        {
            var fromUtc = DateTime.SpecifyKind(request.FromDate.Value.Date, DateTimeKind.Utc);
            query = query.Where(t => t.CreatedAt >= fromUtc);
        }

        if (request.ToDate.HasValue)
        {
            var toUtcExclusive = DateTime.SpecifyKind(request.ToDate.Value.Date.AddDays(1), DateTimeKind.Utc);
            query = query.Where(t => t.CreatedAt < toUtcExclusive);
        }

        var totalCount = await query.CountAsync(cancellationToken);

        // 4. Deterministic Sort & Server-Side Projection
        var isStudent = role == UserRole.Student;
        var items = await query
            .OrderByDescending(t => t.CreatedAt)
            .ThenBy(t => t.Id)
            .Skip((request.PageNumber - 1) * request.PageSize)
            .Take(request.PageSize)
            .Select(t => new UserTransactionDto(
                t.Id,
                t.BookingId,
                t.Booking.Subject.Name,
                isStudent ? t.Booking.TutorProfile.User.FullName : t.Booking.StudentProfile.User.FullName,
                t.Amount,
                isStudent ? null : (decimal?)t.PlatformFeeAmount,
                isStudent ? null : (decimal?)t.PayoutAmount,
                t.Status,
                t.PaymentGatewayRef,
                t.CreatedAt,
                t.ReleasedAt,
                t.RefundedAt
            )
            {
                Type = t.Type,
                ServiceTitle = t.Booking.Service.Title,
                BookingStatus = t.Booking.Status,
                PaymentSource = t.Type != TransactionType.BookingPayment ? null
                    : t.PaymentGatewayRef != null && t.PaymentGatewayRef.StartsWith("STUDENT_WALLET:") ? "StudentWallet"
                    : t.PaymentGatewayRef != null && (t.PaymentGatewayRef.StartsWith("THB") || t.PaymentGatewayRef.StartsWith("VNPAY")) ? "VnPay"
                    : t.Status != TransactionStatus.Pending && t.Status != TransactionStatus.Failed &&
                        _context.WalletTransactions.Any(w => (w.Wallet.UserId == t.Booking.StudentProfile.UserId ||
                            w.Wallet.StudentProfileId == t.Booking.StudentProfileId) &&
                            w.Type == WalletTransactionType.CoursePaymentDebit && w.ReferenceType == "Booking" &&
                            w.ReferenceId == t.BookingId && w.Amount == t.Amount &&
                            w.CreatedAt >= t.CreatedAt.AddMinutes(-5) && w.CreatedAt <= t.CreatedAt.AddMinutes(5)) ? "StudentWallet" : null,
                EnrollmentId = _context.Enrollments.Where(e => e.BookingId == t.BookingId)
                    .Select(e => (Guid?)e.Id).FirstOrDefault()
            })
            .ToListAsync(cancellationToken);

        return new PagedResult<UserTransactionDto>(items, totalCount, request.PageNumber, request.PageSize);
    }
}
