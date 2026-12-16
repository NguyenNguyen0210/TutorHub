using MediatR;
using TutorHub.Application.Features.Wallets.DTOs;

namespace TutorHub.Application.Features.Wallets.GetAdminWithdrawalById;

public record GetAdminWithdrawalByIdQuery(Guid WithdrawalId) : IRequest<WithdrawalDto>;
