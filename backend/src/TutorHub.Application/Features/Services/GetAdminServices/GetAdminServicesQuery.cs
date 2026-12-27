using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Common.Search;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Services.GetAdminServices;

public record GetAdminServicesQuery(string? Search = null, ServiceStatus? Status = null, Guid? TutorUserId = null,
    Guid? ServiceId = null, int PageNumber = 1, int PageSize = 10) : IRequest<PagedResult<AdminServiceDto>>;
