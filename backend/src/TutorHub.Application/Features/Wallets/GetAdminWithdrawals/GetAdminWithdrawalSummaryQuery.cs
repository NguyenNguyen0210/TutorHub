using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Wallets.GetAdminWithdrawals;

public record GetAdminWithdrawalSummaryQuery : IRequest<AdminWithdrawalSummaryDto>;
