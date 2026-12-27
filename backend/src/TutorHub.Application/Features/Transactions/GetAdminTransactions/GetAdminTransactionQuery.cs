using MediatR;
using TutorHub.Application.Features.Transactions.DTOs;

namespace TutorHub.Application.Features.Transactions.GetAdminTransactions;

public record GetAdminTransactionQuery(Guid Id) : IRequest<AdminTransactionDto>;
