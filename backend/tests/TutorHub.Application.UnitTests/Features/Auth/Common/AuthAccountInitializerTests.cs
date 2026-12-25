using FluentAssertions;
using Moq;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Features.Auth.Common;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.UnitTests.Features.Auth.Common;

public class AuthAccountInitializerTests
{
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly List<User> _users = [];
    private readonly List<StudentProfile> _studentProfiles = [];
    private readonly List<TutorProfile> _tutorProfiles = [];
    private readonly List<Wallet> _wallets = [];
    private readonly List<Notification> _notifications = [];

    public AuthAccountInitializerTests()
    {
        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(_users).Object);
        _contextMock.Setup(c => c.StudentProfiles).Returns(MockDbSetHelper.CreateMockDbSet(_studentProfiles).Object);
        _contextMock.Setup(c => c.TutorProfiles).Returns(MockDbSetHelper.CreateMockDbSet(_tutorProfiles).Object);
        _contextMock.Setup(c => c.Wallets).Returns(MockDbSetHelper.CreateMockDbSet(_wallets).Object);
        _contextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(_notifications).Object);
    }

    [Fact]
    public void StageAccount_ForStudent_CreatesProfileWalletAndWelcomeNotificationWithoutSaving()
    {
        var now = new DateTime(2026, 12, 25, 4, 0, 0, DateTimeKind.Utc);

        var (user, welcome) = AuthAccountInitializer.StageAccount(
            _contextMock.Object,
            normalizedEmail: "student@example.com",
            passwordHash: "$2a$12$hash",
            fullName: "Nguyen Van A",
            role: UserRole.Student,
            now: now,
            phone: "0912345678",
            avatarUrl: "https://example.com/avatar.png");

        user.Status.Should().Be(AccountStatus.Active);
        user.CreatedAt.Should().Be(now);
        user.Phone.Should().Be("0912345678");
        user.AvatarUrl.Should().Be("https://example.com/avatar.png");
        user.StudentProfile.Should().NotBeNull();

        _users.Should().ContainSingle(u => u.Id == user.Id);
        _studentProfiles.Should().ContainSingle(s => s.Id == user.StudentProfile!.Id && s.UserId == user.Id);
        _wallets.Should().ContainSingle(w =>
            w.UserId == user.Id &&
            w.StudentProfileId == user.StudentProfile!.Id &&
            w.CreatedAt == now &&
            w.UpdatedAt == now);
        _notifications.Should().ContainSingle(n =>
            n.Id == welcome.Id &&
            n.UserId == user.Id &&
            n.Type == "Welcome" &&
            n.DeduplicationKey == $"account:welcome:{user.Id}" &&
            n.CreatedAt == now);

        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void StageAccount_ForTutor_DoesNotCreateTutorProfileOrWalletBeforeAdminApproval()
    {
        var now = new DateTime(2026, 12, 25, 4, 0, 0, DateTimeKind.Utc);

        var (user, welcome) = AuthAccountInitializer.StageAccount(
            _contextMock.Object,
            normalizedEmail: "tutor@example.com",
            passwordHash: "$2a$12$hash",
            fullName: "Tran Thi B",
            role: UserRole.Tutor,
            now: now);

        user.Role.Should().Be(UserRole.Tutor);
        user.Status.Should().Be(AccountStatus.Active);
        user.StudentProfile.Should().BeNull();

        _users.Should().ContainSingle(u => u.Id == user.Id);
        _studentProfiles.Should().BeEmpty();
        _tutorProfiles.Should().BeEmpty();
        _wallets.Should().BeEmpty();
        _notifications.Should().ContainSingle(n => n.Id == welcome.Id && n.Type == "Welcome");

        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}
