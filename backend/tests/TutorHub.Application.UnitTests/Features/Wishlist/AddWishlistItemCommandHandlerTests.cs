using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Wishlist.AddWishlistItem;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Persistence;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Wishlist;

public class AddWishlistItemCommandHandlerTests
{
    private readonly Mock<ICurrentUserService> _currentUserMock = new();
    private readonly IClock _clock = Mock.Of<IClock>(c => c.UtcNow == new DateTime(2026, 12, 15, 11, 0, 0, DateTimeKind.Utc));

    private static AppDbContext CreateInMemoryDbContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new AppDbContext(options);
    }

    private static (User TutorUser, TutorProfile TutorProfile, Service Service) SeedPublishedService(
        AppDbContext db,
        ServiceStatus serviceStatus = ServiceStatus.Published,
        AccountStatus tutorAccountStatus = AccountStatus.Active,
        bool tutorApproved = true)
    {
        var tutorUser = new User
        {
            Id = Guid.NewGuid(),
            Email = $"tutor.{Guid.NewGuid():N}@test.com",
            FullName = "Tutor Jane",
            PasswordHash = "hash",
            Role = UserRole.Tutor,
            Status = tutorAccountStatus
        };
        var tutorProfile = new TutorProfile
        {
            Id = Guid.NewGuid(),
            UserId = tutorUser.Id,
            User = tutorUser,
            Bio = "Bio",
            Education = "MSc"
        };
        if (tutorApproved)
        {
            var app = new TutorApplication { Id = Guid.NewGuid(), UserId = tutorUser.Id, User = tutorUser, Bio = "Bio", Education = "MSc", SubmittedAt = DateTime.UtcNow };
            app.Approve(Guid.NewGuid());
            db.TutorApplications.Add(app);
        }

        var category = new Category { Id = Guid.NewGuid(), Name = "Math" };
        var subject = new Subject { Id = Guid.NewGuid(), Name = "Algebra", CategoryId = category.Id, Category = category };
        var service = new Service
        {
            Id = Guid.NewGuid(),
            TutorProfileId = tutorProfile.Id,
            TutorProfile = tutorProfile,
            SubjectId = subject.Id,
            Subject = subject,
            Title = "Algebra Intensive",
            Description = "Desc",
            Price = 500_000m,
            TotalSessions = 5,
            SessionDurationMinutes = 60
        }.WithStatus(serviceStatus);

        db.Categories.Add(category);
        db.Subjects.Add(subject);
        db.Users.Add(tutorUser);
        db.TutorProfiles.Add(tutorProfile);
        db.Services.Add(service);
        return (tutorUser, tutorProfile, service);
    }

    [Fact]
    public async Task AddTutor_WhenPublicAndActive_SavesIdempotentlyWithClockTimestamp()
    {
        await using var db = CreateInMemoryDbContext();
        var currentUserId = Guid.NewGuid();
        _currentUserMock.Setup(s => s.UserIdOrThrow()).Returns(currentUserId);

        var (_, tutorProfile, _) = SeedPublishedService(db);
        await db.SaveChangesAsync();

        var handler = new AddWishlistItemCommandHandler(db, _currentUserMock.Object, _clock);

        var first = await handler.Handle(new AddWishlistItemCommand(WishlistItemType.Tutor, tutorProfile.Id), CancellationToken.None);
        var second = await handler.Handle(new AddWishlistItemCommand(WishlistItemType.Tutor, tutorProfile.Id), CancellationToken.None);

        first.IsFavorited.Should().BeTrue();
        second.IsFavorited.Should().BeTrue();
        var saved = await db.WishlistItems.SingleAsync();
        saved.TutorProfileId.Should().Be(tutorProfile.Id);
        saved.CreatedAt.Should().Be(_clock.UtcNow);
    }

    [Fact]
    public async Task AddTutor_WhenOwnProfile_ThrowsBadRequestException()
    {
        await using var db = CreateInMemoryDbContext();
        var (tutorUser, tutorProfile, _) = SeedPublishedService(db);
        await db.SaveChangesAsync();

        _currentUserMock.Setup(s => s.UserIdOrThrow()).Returns(tutorUser.Id);
        var handler = new AddWishlistItemCommandHandler(db, _currentUserMock.Object, _clock);

        var act = () => handler.Handle(new AddWishlistItemCommand(WishlistItemType.Tutor, tutorProfile.Id), CancellationToken.None);

        await act.Should().ThrowAsync<BadRequestException>();
    }

    [Theory]
    [InlineData(AccountStatus.Suspended, true)]
    [InlineData(AccountStatus.Active, false)]
    public async Task AddTutor_WhenUnavailableOrUnapproved_ThrowsBadRequestException(AccountStatus status, bool approved)
    {
        await using var db = CreateInMemoryDbContext();
        var (_, tutorProfile, _) = SeedPublishedService(db, tutorAccountStatus: status, tutorApproved: approved);
        await db.SaveChangesAsync();

        _currentUserMock.Setup(s => s.UserIdOrThrow()).Returns(Guid.NewGuid());
        var handler = new AddWishlistItemCommandHandler(db, _currentUserMock.Object, _clock);

        var act = () => handler.Handle(new AddWishlistItemCommand(WishlistItemType.Tutor, tutorProfile.Id), CancellationToken.None);

        await act.Should().ThrowAsync<BadRequestException>();
    }

    [Fact]
    public async Task AddService_WhenPublished_SavesIdempotently()
    {
        await using var db = CreateInMemoryDbContext();
        var currentUserId = Guid.NewGuid();
        _currentUserMock.Setup(s => s.UserIdOrThrow()).Returns(currentUserId);

        var (_, _, service) = SeedPublishedService(db);
        await db.SaveChangesAsync();

        var handler = new AddWishlistItemCommandHandler(db, _currentUserMock.Object, _clock);

        var first = await handler.Handle(new AddWishlistItemCommand(WishlistItemType.Service, service.Id), CancellationToken.None);
        var second = await handler.Handle(new AddWishlistItemCommand(WishlistItemType.Service, service.Id), CancellationToken.None);

        first.IsFavorited.Should().BeTrue();
        second.IsFavorited.Should().BeTrue();
        (await db.WishlistItems.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task AddService_WhenOwnService_ThrowsBadRequestException()
    {
        await using var db = CreateInMemoryDbContext();
        var (tutorUser, _, service) = SeedPublishedService(db);
        await db.SaveChangesAsync();

        _currentUserMock.Setup(s => s.UserIdOrThrow()).Returns(tutorUser.Id);
        var handler = new AddWishlistItemCommandHandler(db, _currentUserMock.Object, _clock);

        var act = () => handler.Handle(new AddWishlistItemCommand(WishlistItemType.Service, service.Id), CancellationToken.None);

        await act.Should().ThrowAsync<BadRequestException>();
    }

    [Theory]
    [InlineData(ServiceStatus.Draft)]
    [InlineData(ServiceStatus.Paused)]
    [InlineData(ServiceStatus.Unpublished)]
    [InlineData(ServiceStatus.SuspendedByAdmin)]
    public async Task AddService_WhenNotPublished_ThrowsBadRequestException(ServiceStatus status)
    {
        await using var db = CreateInMemoryDbContext();
        var (_, _, service) = SeedPublishedService(db, serviceStatus: status);
        await db.SaveChangesAsync();

        _currentUserMock.Setup(s => s.UserIdOrThrow()).Returns(Guid.NewGuid());
        var handler = new AddWishlistItemCommandHandler(db, _currentUserMock.Object, _clock);

        var act = () => handler.Handle(new AddWishlistItemCommand(WishlistItemType.Service, service.Id), CancellationToken.None);

        await act.Should().ThrowAsync<BadRequestException>();
    }

    [Fact]
    public async Task AddService_WhenConcurrentUniqueViolationOccurs_ReturnsIdempotentSuccess()
    {
        var tutorUser = new User { Id = Guid.NewGuid(), Status = AccountStatus.Active, TutorApplications = new List<TutorApplication>() };
        var app = new TutorApplication { Id = Guid.NewGuid(), UserId = tutorUser.Id };
        app.Approve(Guid.NewGuid());
        tutorUser.TutorApplications.Add(app);
        var tutorProfile = new TutorProfile { Id = Guid.NewGuid(), UserId = tutorUser.Id, User = tutorUser };
        var service = new Service { Id = Guid.NewGuid(), TutorProfileId = tutorProfile.Id, TutorProfile = tutorProfile, Title = "Course" }.WithStatus(ServiceStatus.Published);

        var dbMock = new Mock<IAppDbContext>();
        dbMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        dbMock.Setup(c => c.WishlistItems).Returns(MockDbSetHelper.CreateMockDbSet(new List<WishlistItem>()).Object);
        dbMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DbUpdateException("duplicate", new FakeUniqueConstraintException("23505", DbUpdateExceptionExtensions.WishlistItemsUserServiceIndex)));

        _currentUserMock.Setup(s => s.UserIdOrThrow()).Returns(Guid.NewGuid());
        var handler = new AddWishlistItemCommandHandler(dbMock.Object, _currentUserMock.Object, _clock);

        var result = await handler.Handle(new AddWishlistItemCommand(WishlistItemType.Service, service.Id), CancellationToken.None);

        result.IsFavorited.Should().BeTrue();
    }

    private sealed class FakeUniqueConstraintException(string sqlState, string constraintName) : Exception($"duplicate key violates \"{constraintName}\"")
    {
        public string SqlState { get; } = sqlState;
        public string ConstraintName { get; } = constraintName;
    }
}
