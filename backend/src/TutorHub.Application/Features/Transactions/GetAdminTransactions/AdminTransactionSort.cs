using MediatR;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.Transactions.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Transactions.GetAdminTransactions;

public enum AdminTransactionSort { Newest, Oldest, AmountDesc, AmountAsc }
