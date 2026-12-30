using MediatR;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Wallets.GetAdminWithdrawals;

public record GetAdminWithdrawalSummaryQuery(UserRole? Role = null) : IRequest<AdminWithdrawalSummaryDto>;
