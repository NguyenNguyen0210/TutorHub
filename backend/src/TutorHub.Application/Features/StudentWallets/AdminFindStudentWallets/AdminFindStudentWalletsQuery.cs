using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Common.Search;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.StudentWallets.AdminFindStudentWallets;

public record AdminFindStudentWalletsQuery(string Search, int PageNumber = 1) : IRequest<PagedResult<AdminStudentWalletDto>>;
