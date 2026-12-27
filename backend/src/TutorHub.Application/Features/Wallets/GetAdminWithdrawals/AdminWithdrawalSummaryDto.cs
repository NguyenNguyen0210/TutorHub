using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Wallets.GetAdminWithdrawals;

public record AdminWithdrawalSummaryDto(int PendingCount, int ProcessingCount, int TotalCount);
