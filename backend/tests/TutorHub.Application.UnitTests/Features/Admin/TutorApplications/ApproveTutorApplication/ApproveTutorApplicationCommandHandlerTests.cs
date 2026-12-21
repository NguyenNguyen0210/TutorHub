using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.TutorApplications.ApproveTutorApplication;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.UnitTests.Common.Builders;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Admin.TutorApplications.ApproveTutorApplication;

public class ApproveTutorApplicationCommandHandlerTests
{
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly Mock<IAuditLogService> _auditLogMock = new();
    private readonly StubCurrentUserService _currentUser = new();
    private readonly ApproveTutorApplicationCommandHandler _handler;

    public ApproveTutorApplicationCommandHandlerTests()
    {
        var clock = Mock.Of<IClock>(c => c.UtcNow == new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc));
        _handler = new ApproveTutorApplicationCommandHandler(new RecordingEmailSender().CreateService(_contextMock.Object), _contextMock.Object, clock, _currentUser, _auditLogMock.Object);
    }

    [Fact]
    public async Task Handle_PendingApplication_CreatesProfileWalletAndWritesAuditLog()
    {
        var adminId = Guid.NewGuid();
        _currentUser.Set(adminId, UserRole.Admin);

        var applicant = new UserBuilder().WithRole(UserRole.Tutor).Build();
        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { applicant }).Object);
        var pendingApp = new TutorApplication
        {
            Id = Guid.NewGuid(),
            UserId = applicant.Id,
            User = applicant,
            Bio = "Experienced tutor",
            Education = "BSc Mathematics",
            ExperienceYears = 4,
            SubmittedAt = DateTime.UtcNow
        };

        var profiles = new List<TutorProfile>();
        var wallets = new List<Wallet>();
        var notifications = new List<Notification>();

        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { pendingApp }).Object);
        _contextMock.Setup(c => c.TutorProfiles).Returns(MockDbSetHelper.CreateMockDbSet(profiles).Object);
        _contextMock.Setup(c => c.Wallets).Returns(MockDbSetHelper.CreateMockDbSet(wallets).Object);
        _contextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notifications).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var result = await _handler.Handle(new ApproveTutorApplicationCommand(pendingApp.Id), CancellationToken.None);

        result.Status.Should().Be(TutorApplicationStatus.Approved.ToString());
        profiles.Should().ContainSingle(p => p.UserId == applicant.Id);
        wallets.Should().ContainSingle(w => w.UserId == applicant.Id && w.TutorProfileId == profiles[0].Id);
        _auditLogMock.Verify(a => a.LogAsync(
            "TutorApplicationApproved",
            "TutorApplication",
            pendingApp.Id.ToString(),
            adminId,
            It.IsAny<object>(),
            It.IsAny<object>(),
            null,
            null,
            null,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_WhenWalletUniqueConstraintViolated_ThrowsConflictException()
    {
        var adminId = Guid.NewGuid();
        _currentUser.Set(adminId, UserRole.Admin);

        var applicant = new UserBuilder().WithRole(UserRole.Tutor).Build();
        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { applicant }).Object);
        var pendingApp = new TutorApplication
        {
            Id = Guid.NewGuid(),
            UserId = applicant.Id,
            User = applicant,
            Bio = "Experienced tutor",
            Education = "BSc Mathematics",
            ExperienceYears = 4,
            SubmittedAt = DateTime.UtcNow
        };

        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { pendingApp }).Object);
        _contextMock.Setup(c => c.TutorProfiles).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorProfile>()).Object);
        _contextMock.Setup(c => c.Wallets).Returns(MockDbSetHelper.CreateMockDbSet(new List<Wallet>()).Object);
        _contextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(new List<Notification>()).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DbUpdateException("Duplicate", new FakePostgresUniqueException("23505", DbUpdateExceptionExtensions.WalletsUserIdIndex)));

        var act = () => _handler.Handle(new ApproveTutorApplicationCommand(pendingApp.Id), CancellationToken.None);

        await act.Should().ThrowAsync<ConflictException>();
    }

    [Fact]
    public async Task Handle_WhenStatusConcurrencyTokenConflicts_ThrowsConflictException()
    {
        var adminId = Guid.NewGuid();
        _currentUser.Set(adminId, UserRole.Admin);

        var applicant = new UserBuilder().WithRole(UserRole.Student).Build();
        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { applicant }).Object);
        var pendingApp = new TutorApplication
        {
            Id = Guid.NewGuid(),
            UserId = applicant.Id,
            User = applicant,
            Bio = "Experienced tutor",
            Education = "BSc Mathematics",
            ExperienceYears = 4,
            SubmittedAt = DateTime.UtcNow
        };

        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { pendingApp }).Object);
        _contextMock.Setup(c => c.TutorProfiles).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorProfile>()).Object);
        _contextMock.Setup(c => c.Wallets).Returns(MockDbSetHelper.CreateMockDbSet(new List<Wallet>()).Object);
        _contextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(new List<Notification>()).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DbUpdateConcurrencyException("Concurrent status update"));

        var act = () => _handler.Handle(new ApproveTutorApplicationCommand(pendingApp.Id), CancellationToken.None);

        await act.Should().ThrowAsync<ConflictException>();
    }

    private sealed class FakePostgresUniqueException(string sqlState, string constraintName) : Exception($"duplicate key value violates unique constraint \"{constraintName}\"")
    {
        public string SqlState { get; } = sqlState;
        public string ConstraintName { get; } = constraintName;
    }
}
