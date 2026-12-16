using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Wishlist.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Wishlist.AddWishlistItem;

public class AddWishlistItemCommandHandler : IRequestHandler<AddWishlistItemCommand, WishlistActionResultDto>
{
    private readonly IAppDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IClock _clock;

    public AddWishlistItemCommandHandler(
        IAppDbContext context,
        ICurrentUserService currentUserService,
        IClock clock)
    {
        _context = context;
        _currentUserService = currentUserService;
        _clock = clock;
    }

    public async Task<WishlistActionResultDto> Handle(AddWishlistItemCommand request, CancellationToken cancellationToken)
    {
        var currentUserId = _currentUserService.UserIdOrThrow();

        if (request.ItemType == WishlistItemType.Tutor)
        {
            return await AddTutorAsync(currentUserId, request.ItemId, cancellationToken);
        }

        if (request.ItemType == WishlistItemType.Service)
        {
            return await AddServiceAsync(currentUserId, request.ItemId, cancellationToken);
        }

        throw new BadRequestException("Loại mục lưu không hợp lệ.");
    }

    private async Task<WishlistActionResultDto> AddTutorAsync(Guid currentUserId, Guid tutorProfileId, CancellationToken cancellationToken)
    {
        var tutor = await _context.TutorProfiles
            .AsNoTracking()
            .Where(t => t.Id == tutorProfileId)
            .Select(t => new
            {
                t.Id,
                t.UserId,
                UserStatus = t.User.Status,
                IsApproved = t.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved)
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (tutor == null)
        {
            throw new NotFoundException(nameof(TutorProfile), tutorProfileId);
        }

        if (tutor.UserId == currentUserId)
        {
            throw new BadRequestException("Bạn không thể lưu chính hồ sơ gia sư của mình.");
        }

        if (tutor.UserStatus != AccountStatus.Active || !tutor.IsApproved)
        {
            throw new BadRequestException("Gia sư hiện không còn khả dụng để lưu.");
        }

        var alreadyExists = await _context.WishlistItems
            .AsNoTracking()
            .AnyAsync(w => w.UserId == currentUserId && w.TutorProfileId == tutorProfileId, cancellationToken);

        if (alreadyExists)
        {
            return new WishlistActionResultDto(true, "Đã lưu gia sư vào danh sách yêu thích.");
        }

        _context.WishlistItems.Add(new WishlistItem
        {
            Id = Guid.NewGuid(),
            UserId = currentUserId,
            ItemType = WishlistItemType.Tutor,
            TutorProfileId = tutorProfileId,
            CreatedAt = _clock.UtcNow
        });

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(DbUpdateExceptionExtensions.WishlistItemsUserTutorIndex))
        {
            // Idempotent PUT: concurrent duplicate save succeeds with the desired saved state.
        }

        return new WishlistActionResultDto(true, "Đã lưu gia sư vào danh sách yêu thích.");
    }

    private async Task<WishlistActionResultDto> AddServiceAsync(Guid currentUserId, Guid serviceId, CancellationToken cancellationToken)
    {
        var service = await _context.Services
            .AsNoTracking()
            .Where(s => s.Id == serviceId)
            .Select(s => new
            {
                s.Id,
                s.Status,
                TutorUserId = s.TutorProfile.UserId,
                TutorUserStatus = s.TutorProfile.User.Status,
                IsTutorApproved = s.TutorProfile.User.TutorApplications.Any(a => a.Status == TutorApplicationStatus.Approved)
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (service == null)
        {
            throw new NotFoundException(nameof(Service), serviceId);
        }

        if (service.TutorUserId == currentUserId)
        {
            throw new BadRequestException("Bạn không thể lưu chính gói học của mình.");
        }

        if (service.Status != ServiceStatus.Published ||
            service.TutorUserStatus != AccountStatus.Active ||
            !service.IsTutorApproved)
        {
            throw new BadRequestException("Gói học hiện không còn khả dụng để lưu.");
        }

        var alreadyExists = await _context.WishlistItems
            .AsNoTracking()
            .AnyAsync(w => w.UserId == currentUserId && w.ServiceId == serviceId, cancellationToken);

        if (alreadyExists)
        {
            return new WishlistActionResultDto(true, "Đã lưu dịch vụ vào danh sách yêu thích.");
        }

        _context.WishlistItems.Add(new WishlistItem
        {
            Id = Guid.NewGuid(),
            UserId = currentUserId,
            ItemType = WishlistItemType.Service,
            ServiceId = serviceId,
            CreatedAt = _clock.UtcNow
        });

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(DbUpdateExceptionExtensions.WishlistItemsUserServiceIndex))
        {
            // Idempotent PUT: concurrent duplicate save succeeds with the desired saved state.
        }

        return new WishlistActionResultDto(true, "Đã lưu dịch vụ vào danh sách yêu thích.");
    }
}
