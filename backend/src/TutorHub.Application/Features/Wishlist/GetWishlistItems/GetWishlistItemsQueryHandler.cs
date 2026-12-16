using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.Reviews.Common;
using TutorHub.Application.Features.Wishlist.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Wishlist.GetWishlistItems;

public class GetWishlistItemsQueryHandler : IRequestHandler<GetWishlistItemsQuery, PagedResult<object>>
{
    private const string UnavailableTutorTitle = "Gia sư hiện không còn khả dụng";
    private const string UnavailableServiceTitle = "Gói học hiện không còn khả dụng";

    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public GetWishlistItemsQueryHandler(IAppDbContext context, ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<PagedResult<object>> Handle(GetWishlistItemsQuery request, CancellationToken cancellationToken)
    {
        var currentUserId = _currentUserService.UserIdOrThrow();
        var page = request.PageNumber <= 0 ? 1 : request.PageNumber;
        var pageSize = request.PageSize <= 0 ? 10 : Math.Min(request.PageSize, 50);

        if (request.Type == WishlistItemType.Tutor)
        {
            var projected = _context.WishlistItems
                .AsNoTracking()
                .Where(w => w.UserId == currentUserId && w.ItemType == WishlistItemType.Tutor && w.TutorProfileId != null)
                .OrderByDescending(w => w.CreatedAt)
                .ThenByDescending(w => w.Id)
                .Select(w => new WishlistTutorDto
                {
                    Id = w.Id,
                    TutorProfileId = w.TutorProfileId!.Value,
                    IsAvailable = w.TutorProfile != null &&
                                  w.TutorProfile.User.Status == AccountStatus.Active &&
                                  w.TutorProfile.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved),
                    FullName = w.TutorProfile != null &&
                               w.TutorProfile.User.Status == AccountStatus.Active &&
                               w.TutorProfile.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved)
                        ? w.TutorProfile.User.FullName
                        : UnavailableTutorTitle,
                    AvatarUrl = w.TutorProfile != null &&
                                w.TutorProfile.User.Status == AccountStatus.Active &&
                                w.TutorProfile.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved)
                        ? w.TutorProfile.User.AvatarUrl
                        : null,
                    Bio = w.TutorProfile != null &&
                          w.TutorProfile.User.Status == AccountStatus.Active &&
                          w.TutorProfile.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved)
                        ? w.TutorProfile.Bio
                        : string.Empty,
                    Education = w.TutorProfile != null &&
                                w.TutorProfile.User.Status == AccountStatus.Active &&
                                w.TutorProfile.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved)
                        ? w.TutorProfile.Education
                        : string.Empty,
                    ExperienceYears = w.TutorProfile != null &&
                                      w.TutorProfile.User.Status == AccountStatus.Active &&
                                      w.TutorProfile.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved)
                        ? w.TutorProfile.ExperienceYears
                        : 0,
                    IsVerified = w.TutorProfile != null &&
                                 w.TutorProfile.User.Status == AccountStatus.Active &&
                                 w.TutorProfile.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved),
                    MinPrice = w.TutorProfile != null &&
                               w.TutorProfile.User.Status == AccountStatus.Active &&
                               w.TutorProfile.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved)
                        ? (w.TutorProfile.Services
                            .Where(s => s.Status == ServiceStatus.Published && !s.IsDeleted)
                            .Select(s => (decimal?)s.Price)
                            .Min() ?? 0)
                        : 0,
                    Subjects = w.TutorProfile != null
                        ? w.TutorProfile.TutorSubjects
                            .Where(ts => ts.IsActive && ts.Subject != null && ts.Subject.IsActive)
                            .Select(ts => ts.Subject.Name)
                            .ToList()
                        : new List<string>(),
                    FavoritedAt = w.CreatedAt
                });

            var paged = await PagedResult<WishlistTutorDto>.CreateAsync(projected, page, pageSize, cancellationToken);

            var availableTutorIds = paged.Items
                .Where(i => i.IsAvailable)
                .Select(i => i.TutorProfileId)
                .Distinct()
                .ToList();

            var ratingMap = availableTutorIds.Count > 0
                ? await _context.GetTutorRatingsAsync(availableTutorIds, cancellationToken)
                : new Dictionary<Guid, (decimal RatingAvg, int TotalReviews)>();

            foreach (var item in paged.Items)
            {
                if (!item.IsAvailable)
                {
                    item.Subjects = new List<string>();
                    continue;
                }

                if (ratingMap.TryGetValue(item.TutorProfileId, out var stats))
                {
                    item.RatingAvg = stats.RatingAvg;
                    item.TotalReviews = stats.TotalReviews;
                }
            }

            return new PagedResult<object>(paged.Items.Cast<object>().ToList(), paged.TotalCount, paged.PageNumber, paged.PageSize);
        }

        if (request.Type == WishlistItemType.Service)
        {
            var projected = _context.WishlistItems
                .AsNoTracking()
                .Where(w => w.UserId == currentUserId && w.ItemType == WishlistItemType.Service && w.ServiceId != null)
                .OrderByDescending(w => w.CreatedAt)
                .ThenByDescending(w => w.Id)
                .Select(w => new WishlistServiceDto
                {
                    Id = w.Id,
                    ServiceId = w.ServiceId!.Value,
                    // Service has a Global Query Filter (!IsDeleted), so soft-deleted services arrive as w.Service == null.
                    IsAvailable = w.Service != null &&
                                  w.Service.Status == ServiceStatus.Published &&
                                  w.Service.TutorProfile.User.Status == AccountStatus.Active &&
                                  w.Service.TutorProfile.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved),
                    TutorProfileId = w.Service != null &&
                                     w.Service.Status == ServiceStatus.Published &&
                                     w.Service.TutorProfile.User.Status == AccountStatus.Active &&
                                     w.Service.TutorProfile.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved)
                        ? w.Service.TutorProfileId
                        : Guid.Empty,
                    TutorName = w.Service != null &&
                                w.Service.Status == ServiceStatus.Published &&
                                w.Service.TutorProfile.User.Status == AccountStatus.Active &&
                                w.Service.TutorProfile.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved)
                        ? w.Service.TutorProfile.User.FullName
                        : string.Empty,
                    TutorAvatar = w.Service != null &&
                                  w.Service.Status == ServiceStatus.Published &&
                                  w.Service.TutorProfile.User.Status == AccountStatus.Active &&
                                  w.Service.TutorProfile.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved)
                        ? w.Service.TutorProfile.User.AvatarUrl
                        : null,
                    Title = w.Service != null &&
                            w.Service.Status == ServiceStatus.Published &&
                            w.Service.TutorProfile.User.Status == AccountStatus.Active &&
                            w.Service.TutorProfile.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved)
                        ? w.Service.Title
                        : UnavailableServiceTitle,
                    Description = w.Service != null &&
                                  w.Service.Status == ServiceStatus.Published &&
                                  w.Service.TutorProfile.User.Status == AccountStatus.Active &&
                                  w.Service.TutorProfile.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved)
                        ? w.Service.Description
                        : null,
                    Price = w.Service != null &&
                            w.Service.Status == ServiceStatus.Published &&
                            w.Service.TutorProfile.User.Status == AccountStatus.Active &&
                            w.Service.TutorProfile.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved)
                        ? w.Service.Price
                        : 0,
                    TotalSessions = w.Service != null &&
                                    w.Service.Status == ServiceStatus.Published &&
                                    w.Service.TutorProfile.User.Status == AccountStatus.Active &&
                                    w.Service.TutorProfile.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved)
                        ? w.Service.TotalSessions
                        : 0,
                    SessionDurationMinutes = w.Service != null &&
                                             w.Service.Status == ServiceStatus.Published &&
                                             w.Service.TutorProfile.User.Status == AccountStatus.Active &&
                                             w.Service.TutorProfile.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved)
                        ? w.Service.SessionDurationMinutes
                        : 0,
                    CoverImageUrl = w.Service != null &&
                                    w.Service.Status == ServiceStatus.Published &&
                                    w.Service.TutorProfile.User.Status == AccountStatus.Active &&
                                    w.Service.TutorProfile.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved)
                        ? w.Service.CoverImageUrl
                        : null,
                    SubjectName = w.Service != null &&
                                  w.Service.Status == ServiceStatus.Published &&
                                  w.Service.TutorProfile.User.Status == AccountStatus.Active &&
                                  w.Service.TutorProfile.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved) &&
                                  w.Service.Subject != null
                        ? w.Service.Subject.Name
                        : string.Empty,
                    FavoritedAt = w.CreatedAt
                });

            var paged = await PagedResult<WishlistServiceDto>.CreateAsync(projected, page, pageSize, cancellationToken);
            return new PagedResult<object>(paged.Items.Cast<object>().ToList(), paged.TotalCount, paged.PageNumber, paged.PageSize);
        }

        throw new BadRequestException("Loại mục lưu không hợp lệ.");
    }
}
