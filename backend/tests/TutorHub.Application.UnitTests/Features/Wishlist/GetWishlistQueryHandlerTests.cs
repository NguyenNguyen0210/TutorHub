using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Features.Wishlist.DTOs;
using TutorHub.Application.Features.Wishlist.GetWishlistIds;
using TutorHub.Application.Features.Wishlist.GetWishlistItems;
using TutorHub.Application.Features.Wishlist.RemoveWishlistItem;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Persistence;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Wishlist;

public class GetWishlistQueryHandlerTests
{
    private readonly Mock<ICurrentUserService> _currentUserServiceMock = new();

    private static AppDbContext CreateInMemoryDbContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new AppDbContext(options);
    }

    private void SetCurrentUser(Guid userId)
    {
        _currentUserServiceMock.Setup(s => s.UserId).Returns(userId);
        _currentUserServiceMock.Setup(s => s.UserIdOrThrow()).Returns(userId);
    }

    private static TutorApplication CreateApprovedApp(User tutorUser)
    {
        var app = new TutorApplication { Id = Guid.NewGuid(), UserId = tutorUser.Id, User = tutorUser, Bio = "Bio", Education = "Edu", SubmittedAt = DateTime.UtcNow };
        app.Approve(Guid.NewGuid());
        return app;
    }

    [Fact]
    public async Task GetWishlistIds_ReturnsCorrectIds()
    {
        await using var dbContext = CreateInMemoryDbContext();
        var currentUserId = Guid.NewGuid();
        SetCurrentUser(currentUserId);

        var tutorProfileId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();

        dbContext.WishlistItems.AddRange(
            new WishlistItem { Id = Guid.NewGuid(), UserId = currentUserId, ItemType = WishlistItemType.Tutor, TutorProfileId = tutorProfileId, CreatedAt = DateTime.UtcNow },
            new WishlistItem { Id = Guid.NewGuid(), UserId = currentUserId, ItemType = WishlistItemType.Service, ServiceId = serviceId, CreatedAt = DateTime.UtcNow },
            new WishlistItem { Id = Guid.NewGuid(), UserId = Guid.NewGuid(), ItemType = WishlistItemType.Tutor, TutorProfileId = Guid.NewGuid(), CreatedAt = DateTime.UtcNow }
        );
        await dbContext.SaveChangesAsync(CancellationToken.None);

        var handler = new GetWishlistIdsQueryHandler(dbContext, _currentUserServiceMock.Object);
        var result = await handler.Handle(new GetWishlistIdsQuery(), CancellationToken.None);

        result.TutorIds.Should().ContainSingle().Which.Should().Be(tutorProfileId);
        result.ServiceIds.Should().ContainSingle().Which.Should().Be(serviceId);
    }

    [Fact]
    public async Task GetWishlistItems_Tutors_ReturnsAvailableAndMasksUnavailableTutors()
    {
        await using var dbContext = CreateInMemoryDbContext();
        var currentUserId = Guid.NewGuid();
        SetCurrentUser(currentUserId);

        var activeTutorUser = new User { Id = Guid.NewGuid(), Email = "tutor@test.com", FullName = "Tutor Bob", PasswordHash = "hash", Role = UserRole.Tutor, Status = AccountStatus.Active };
        var activeProfile = new TutorProfile { Id = Guid.NewGuid(), UserId = activeTutorUser.Id, User = activeTutorUser, Bio = "Experienced tutor", Education = "PhD", ExperienceYears = 5 };
        var suspendedTutorUser = new User { Id = Guid.NewGuid(), Email = "suspended@test.com", FullName = "Private Suspended Name", PasswordHash = "hash", Role = UserRole.Tutor, Status = AccountStatus.Suspended };
        var suspendedProfile = new TutorProfile { Id = Guid.NewGuid(), UserId = suspendedTutorUser.Id, User = suspendedTutorUser, Bio = "Private Bio", Education = "Private Edu", ExperienceYears = 3 };

        var sameTimestamp = new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);
        dbContext.Users.AddRange(activeTutorUser, suspendedTutorUser);
        dbContext.TutorApplications.AddRange(CreateApprovedApp(activeTutorUser), CreateApprovedApp(suspendedTutorUser));
        dbContext.TutorProfiles.AddRange(activeProfile, suspendedProfile);
        dbContext.WishlistItems.AddRange(
            new WishlistItem { Id = Guid.Parse("00000000-0000-0000-0000-000000000002"), UserId = currentUserId, ItemType = WishlistItemType.Tutor, TutorProfileId = activeProfile.Id, CreatedAt = sameTimestamp },
            new WishlistItem { Id = Guid.Parse("00000000-0000-0000-0000-000000000001"), UserId = currentUserId, ItemType = WishlistItemType.Tutor, TutorProfileId = suspendedProfile.Id, CreatedAt = sameTimestamp }
        );
        await dbContext.SaveChangesAsync(CancellationToken.None);

        var handler = new GetWishlistItemsQueryHandler(dbContext, _currentUserServiceMock.Object);
        var result = await handler.Handle(new GetWishlistItemsQuery(WishlistItemType.Tutor, 1, 10), CancellationToken.None);

        result.TotalCount.Should().Be(2);
        var items = result.Items.Cast<WishlistTutorDto>().ToList();
        // Deterministic tie-breaker: descending by Id when CreatedAt matches
        items[0].TutorProfileId.Should().Be(activeProfile.Id);
        items[0].IsAvailable.Should().BeTrue();
        items[0].FullName.Should().Be("Tutor Bob");

        items[1].TutorProfileId.Should().Be(suspendedProfile.Id);
        items[1].IsAvailable.Should().BeFalse();
        items[1].FullName.Should().NotContain("Private Suspended Name");
        items[1].Bio.Should().BeEmpty();
        items[1].Subjects.Should().BeEmpty();
    }

    [Fact]
    public async Task GetWishlistItems_Services_ReturnsPublishedAndMasksUnpublishedOrSoftDeletedServices()
    {
        await using var dbContext = CreateInMemoryDbContext();
        var currentUserId = Guid.NewGuid();
        SetCurrentUser(currentUserId);

        var category = new Category { Id = Guid.NewGuid(), Name = "Category 1" };
        var subject = new Subject { Id = Guid.NewGuid(), Name = "Physics", CategoryId = category.Id, Category = category };
        var tutorUser = new User { Id = Guid.NewGuid(), Email = "tutor2@test.com", FullName = "Tutor Alice", PasswordHash = "hash", Role = UserRole.Tutor, Status = AccountStatus.Active };
        var tutorProfile = new TutorProfile { Id = Guid.NewGuid(), UserId = tutorUser.Id, User = tutorUser, Bio = "Physics tutor", Education = "MSc" };

        var published = new Service
        {
            Id = Guid.NewGuid(), TutorProfileId = tutorProfile.Id, TutorProfile = tutorProfile,
            SubjectId = subject.Id, Subject = subject, Title = "Physics Mechanics", Description = "Mechanics deep dive",
            Price = 150000, TotalSessions = 5, SessionDurationMinutes = 90
        }.WithStatus(ServiceStatus.Published);

        var unpublished = new Service
        {
            Id = Guid.NewGuid(), TutorProfileId = tutorProfile.Id, TutorProfile = tutorProfile,
            SubjectId = subject.Id, Subject = subject, Title = "Secret Unpublished Package", Description = "Private description",
            Price = 999000, TotalSessions = 8, SessionDurationMinutes = 60
        }.WithStatus(ServiceStatus.Unpublished);

        var softDeleted = new Service
        {
            Id = Guid.NewGuid(), TutorProfileId = tutorProfile.Id, TutorProfile = tutorProfile,
            SubjectId = subject.Id, Subject = subject, Title = "Deleted Package", Description = "Deleted description",
            Price = 777000, TotalSessions = 4, SessionDurationMinutes = 60
        }.WithStatus(ServiceStatus.Published);
        softDeleted.SoftDelete(tutorUser.Id, DateTime.UtcNow);

        dbContext.Categories.Add(category);
        dbContext.Subjects.Add(subject);
        dbContext.Users.Add(tutorUser);
        dbContext.TutorApplications.Add(CreateApprovedApp(tutorUser));
        dbContext.TutorProfiles.Add(tutorProfile);
        dbContext.Services.AddRange(published, unpublished, softDeleted);
        dbContext.WishlistItems.AddRange(
            new WishlistItem { Id = Guid.NewGuid(), UserId = currentUserId, ItemType = WishlistItemType.Service, ServiceId = published.Id, CreatedAt = DateTime.UtcNow },
            new WishlistItem { Id = Guid.NewGuid(), UserId = currentUserId, ItemType = WishlistItemType.Service, ServiceId = unpublished.Id, CreatedAt = DateTime.UtcNow.AddMinutes(-1) },
            new WishlistItem { Id = Guid.NewGuid(), UserId = currentUserId, ItemType = WishlistItemType.Service, ServiceId = softDeleted.Id, CreatedAt = DateTime.UtcNow.AddMinutes(-2) }
        );
        await dbContext.SaveChangesAsync(CancellationToken.None);

        var handler = new GetWishlistItemsQueryHandler(dbContext, _currentUserServiceMock.Object);
        var result = await handler.Handle(new GetWishlistItemsQuery(WishlistItemType.Service, 1, 10), CancellationToken.None);

        result.TotalCount.Should().Be(3);
        var items = result.Items.Cast<WishlistServiceDto>().ToList();

        items[0].ServiceId.Should().Be(published.Id);
        items[0].IsAvailable.Should().BeTrue();
        items[0].Title.Should().Be("Physics Mechanics");
        items[0].TutorName.Should().Be("Tutor Alice");

        items[1].ServiceId.Should().Be(unpublished.Id);
        items[1].IsAvailable.Should().BeFalse();
        items[1].Title.Should().NotContain("Secret Unpublished");
        items[1].Description.Should().BeNull();
        items[1].Price.Should().Be(0);

        items[2].ServiceId.Should().Be(softDeleted.Id);
        items[2].IsAvailable.Should().BeFalse();
        items[2].Title.Should().NotContain("Deleted Package");
        items[2].Description.Should().BeNull();
        items[2].Price.Should().Be(0);
    }

    [Fact]
    public async Task RemoveWishlistItem_WhenExists_RemovesAndReturnsTrue()
    {
        await using var dbContext = CreateInMemoryDbContext();
        var currentUserId = Guid.NewGuid();
        SetCurrentUser(currentUserId);

        var tutorProfileId = Guid.NewGuid();
        dbContext.WishlistItems.Add(new WishlistItem
        {
            Id = Guid.NewGuid(),
            UserId = currentUserId,
            ItemType = WishlistItemType.Tutor,
            TutorProfileId = tutorProfileId,
            CreatedAt = DateTime.UtcNow
        });
        await dbContext.SaveChangesAsync(CancellationToken.None);

        var handler = new RemoveWishlistItemCommandHandler(dbContext, _currentUserServiceMock.Object);
        var result = await handler.Handle(new RemoveWishlistItemCommand(WishlistItemType.Tutor, tutorProfileId), CancellationToken.None);

        result.Should().BeTrue();
        (await dbContext.WishlistItems.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task RemoveWishlistItem_WhenNotExists_ReturnsFalse()
    {
        await using var dbContext = CreateInMemoryDbContext();
        var currentUserId = Guid.NewGuid();
        SetCurrentUser(currentUserId);

        var handler = new RemoveWishlistItemCommandHandler(dbContext, _currentUserServiceMock.Object);
        var result = await handler.Handle(new RemoveWishlistItemCommand(WishlistItemType.Tutor, Guid.NewGuid()), CancellationToken.None);

        result.Should().BeFalse();
    }
}
