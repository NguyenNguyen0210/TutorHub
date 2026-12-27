using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Common.Search;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.StudentWallets.AdminFindStudentWallets;

public record AdminStudentWalletDto(Guid Id, Guid StudentProfileId, Guid UserId, string StudentName,
    string StudentEmail, decimal AvailableBalance, decimal WithdrawingBalance, DateTime UpdatedAt);
