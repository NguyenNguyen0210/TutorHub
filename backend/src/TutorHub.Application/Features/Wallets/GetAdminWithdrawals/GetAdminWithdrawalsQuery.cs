using MediatR;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.Wallets.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Wallets.GetAdminWithdrawals;

public record GetAdminWithdrawalsQuery(
    WithdrawalStatus? Status = null,
    int PageNumber = 1,
    int PageSize = 10,
    string? Search = null,
    UserRole? Role = null,
    Guid? RecordId = null
) : IRequest<PagedResult<WithdrawalDto>>;
