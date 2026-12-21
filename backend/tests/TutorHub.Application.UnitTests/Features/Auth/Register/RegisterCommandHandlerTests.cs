using TutorHub.Application.Features.Notifications;
using System.Net;
using FluentAssertions;
using Moq;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Common.Security;
using TutorHub.Application.Features.Auth.Register;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.UnitTests.Common.Builders;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Auth.Register;

public class RegisterCommandHandlerTests
{
    private readonly RecordingEmailSender _email = new();
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly Mock<IPasswordHasher> _passwordHasherMock = new();
    private readonly RegisterCommandHandler _handler;

    public RegisterCommandHandlerTests()
    {
        _contextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(new List<Notification>()).Object);

        _handler = new RegisterCommandHandler(
            _email.CreateService(_contextMock.Object),
            _contextMock.Object,
            StubClock.Instance,
            _passwordHasherMock.Object);
    }

    [Fact]
    public async Task Handle_ShouldRegisterStudent_WhenRequestIsValid()
    {
        // Arrange
        const string rawPassword = "StudentPassword123!";
        const string hashedPassword = "$2a$11$mocked_student_hashed_password";

        var usersList = new List<User>();
        var studentProfilesList = new List<StudentProfile>();
        var walletsList = new List<Wallet>();

        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(usersList).Object);
        _contextMock.Setup(c => c.StudentProfiles).Returns(MockDbSetHelper.CreateMockDbSet(studentProfilesList).Object);
        _contextMock.Setup(c => c.Wallets).Returns(MockDbSetHelper.CreateMockDbSet(walletsList).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        _passwordHasherMock
            .Setup(h => h.HashPassword(rawPassword))
            .Returns(hashedPassword);

        var command = new RegisterCommand("newstudent@example.com", rawPassword, "Nguyen Van A", "0987654321", UserRole.Student);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.Email.Should().Be("newstudent@example.com");
        result.FullName.Should().Be("Nguyen Van A");
        result.Role.Should().Be("Student");

        // Verify side effects
        usersList.Should().ContainSingle(u => u.Email == "newstudent@example.com");
        var createdUser = usersList.Single();

        // Password security contract: Never stored in plaintext
        createdUser.PasswordHash.Should().NotBe(rawPassword);
        createdUser.PasswordHash.Should().Be(hashedPassword);
        createdUser.Status.Should().Be(AccountStatus.Active);

        studentProfilesList.Should().ContainSingle(s => s.UserId == createdUser.Id);
        walletsList.Should().ContainSingle(w => w.UserId == createdUser.Id && w.StudentProfileId == studentProfilesList.Single().Id);
        _passwordHasherMock.Verify(h => h.HashPassword(rawPassword), Times.Once);
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_ShouldRegisterTutor_WithoutCreatingProfileOrWallet_WhenRequestIsValid()
    {
        // Arrange
        const string rawPassword = "TutorPassword123!";
        const string hashedPassword = "$2a$11$mocked_tutor_hashed_password";

        var usersList = new List<User>();
        var tutorProfilesList = new List<TutorProfile>();
        var walletsList = new List<Wallet>();

        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(usersList).Object);
        _contextMock.Setup(c => c.TutorProfiles).Returns(MockDbSetHelper.CreateMockDbSet(tutorProfilesList).Object);
        _contextMock.Setup(c => c.Wallets).Returns(MockDbSetHelper.CreateMockDbSet(walletsList).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        _passwordHasherMock
            .Setup(h => h.HashPassword(rawPassword))
            .Returns(hashedPassword);

        var command = new RegisterCommand("newtutor@example.com", rawPassword, "Tran Thi B", "0912345678", UserRole.Tutor);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.Role.Should().Be("Tutor");

        // Verify side effects: User is created with Active status, but no TutorProfile and no Wallet
        usersList.Should().ContainSingle(u => u.Email == "newtutor@example.com");
        var createdUser = usersList.Single();
        createdUser.Status.Should().Be(AccountStatus.Active);
        createdUser.Role.Should().Be(UserRole.Tutor);

        tutorProfilesList.Should().BeEmpty();
        walletsList.Should().BeEmpty();

        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("existing@example.com")]
    [InlineData("EXISTING@example.com")] // Case-insensitivity check
    public async Task Handle_ShouldThrowConflictException_WhenEmailAlreadyExists(string inputEmail)
    {
        // Arrange
        var existingUser = new UserBuilder()
            .WithEmail("existing@example.com")
            .Build();

        var usersList = new List<User> { existingUser };
        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(usersList).Object);

        var command = new RegisterCommand(inputEmail, "Password123!", "Nguyen Van C", null, UserRole.Student);

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<ConflictException>();
        ex.Which.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Verify no side effects occurred
        usersList.Should().HaveCount(1);
        _passwordHasherMock.Verify(h => h.HashPassword(It.IsAny<string>()), Times.Never);
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_ShouldCreateWelcomeNotificationAndSendsEmail_WhenUserRegisters()
    {
        // Arrange
        var usersList = new List<User>();
        var studentProfilesList = new List<StudentProfile>();
        var notificationsList = new List<Notification>();

        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(usersList).Object);
        _contextMock.Setup(c => c.StudentProfiles).Returns(MockDbSetHelper.CreateMockDbSet(studentProfilesList).Object);
        _contextMock.Setup(c => c.Wallets).Returns(MockDbSetHelper.CreateMockDbSet(new List<Wallet>()).Object);
        _contextMock.Setup(c => c.Notifications).Returns(MockDbSetHelper.CreateMockDbSet(notificationsList).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        _passwordHasherMock
            .Setup(h => h.HashPassword(It.IsAny<string>()))
            .Returns("$2a$11$hash");

        var command = new RegisterCommand("welcome@example.com", "Password123!", "Nguyen Van D", null, UserRole.Student);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        notificationsList.Should().ContainSingle(n => n.Type == "Welcome" && n.UserId == result.UserId);
        _email.Sent.Should().ContainSingle(e => e.ToEmail == "welcome@example.com");

        var email = _email.Sent.Single();
        email.Subject.Should().Contain("Đăng ký tài khoản thành công");
        email.Body.Should().Contain("Nguyen Van D");
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_ShouldNormalizeEmailToLowercase_AndMapUniqueViolationToConflict()
    {
        var usersList = new List<User>();
        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(usersList).Object);
        _contextMock.Setup(c => c.StudentProfiles).Returns(MockDbSetHelper.CreateMockDbSet(new List<StudentProfile>()).Object);
        _contextMock.Setup(c => c.Wallets).Returns(MockDbSetHelper.CreateMockDbSet(new List<Wallet>()).Object);
        _passwordHasherMock.Setup(h => h.HashPassword(It.IsAny<string>())).Returns("$2a$12$hash");
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var result = await _handler.Handle(
            new RegisterCommand("  Mixed.Case@Example.COM  ", "Password123!", "Nguyen Van E", null, UserRole.Student),
            CancellationToken.None);

        result.Email.Should().Be("mixed.case@example.com");
        usersList.Single().Email.Should().Be("mixed.case@example.com");

        // Concurrent registration race hitting UX_Users_NormalizedEmail maps to ConflictException
        usersList.Clear();
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Microsoft.EntityFrameworkCore.DbUpdateException(
                "duplicate",
                new Npgsql.PostgresException("duplicate", "ERROR", "ERROR", "23505", constraintName: DbUpdateExceptionExtensions.UsersNormalizedEmailIndex)));

        var act = () => _handler.Handle(
            new RegisterCommand("Mixed.Case@Example.COM", "Password123!", "Nguyen Van E", null, UserRole.Student),
            CancellationToken.None);

        await act.Should().ThrowAsync<ConflictException>();
        _email.Sent.Should().ContainSingle();
    }

    [Fact]
    public async Task Register_SmtpFailureAfterSave_DoesNotFailRegistrationOrRetry()
    {
        var saved = false;
        var users = new List<User>();
        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(users).Object);
        _contextMock.Setup(c => c.StudentProfiles).Returns(MockDbSetHelper.CreateMockDbSet(new List<StudentProfile>()).Object);
        _contextMock.Setup(c => c.Wallets).Returns(MockDbSetHelper.CreateMockDbSet(new List<Wallet>()).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Callback(() => saved = true).ReturnsAsync(1);
        var email = new Mock<IEmailSender>();
        var sentAfterSave = false;
        email.Setup(e => e.SendEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(() => sentAfterSave = saved)
            .ThrowsAsync(new TimeoutException());
        var sender = new NotificationService(_contextMock.Object, email.Object, StubClock.Instance,
            Microsoft.Extensions.Options.Options.Create(new TutorHub.Application.Options.EmailOptions { SiteUrl = "https://test.local" }),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<NotificationService>.Instance);
        var handler = new RegisterCommandHandler(sender, _contextMock.Object, StubClock.Instance, _passwordHasherMock.Object);

        var result = await handler.Handle(new RegisterCommand("student@example.com", "Password123!",
            "Student", "0987654321", UserRole.Student), CancellationToken.None);

        result.UserId.Should().Be(users.Single().Id);
        sentAfterSave.Should().BeTrue();
        email.Invocations.Should().ContainSingle();
    }
}
