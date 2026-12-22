using FluentAssertions;
using Moq;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.UnitTests.Common.Builders;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Bookings.CreateBooking;

public class CreateBookingCommandHandlerTests
{
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly Mock<ITransactionLock> _transactionLock = new();
    private readonly StubCurrentUserService _currentUser = new();
    private readonly CreateBookingCommandHandler _handler;

    public CreateBookingCommandHandlerTests()
    {
        _contextMock.Setup(c => c.Bookings).Returns(MockDbSetHelper.CreateMockDbSet(new List<Booking>()).Object);
        _handler = new CreateBookingCommandHandler(
            _contextMock.Object,
            Mock.Of<TutorHub.Application.Abstractions.Time.IClock>(c => c.UtcNow == new DateTime(2026, 9, 6, 0, 0, 0, DateTimeKind.Utc)),
            _currentUser,
            _transactionLock.Object);
    }

    [Fact]
    public void Constructor_RejectsNullLock()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new CreateBookingCommandHandler(_contextMock.Object, Mock.Of<IClock>(), _currentUser, null!));
    }

    private static (Service service, StudentProfile studentProfile, TutorProfile tutorProfile, User studentUser, User tutorUser, TutorApplication tutorApp, TutorSubject tutorSubject) CreateTestAggregate(
        ServiceStatus serviceStatus = ServiceStatus.Published,
        TutorApplicationStatus appStatus = TutorApplicationStatus.Approved,
        AccountStatus accountStatus = AccountStatus.Active,
        bool subjectActive = true,
        bool tutorSubjectActive = true)
    {
        var studentUser = new UserBuilder().WithRole(UserRole.Student).Build();
        var studentProfile = new StudentProfile { Id = Guid.NewGuid(), UserId = studentUser.Id, User = studentUser };

        var tutorUser = new UserBuilder()
            .WithRole(UserRole.Tutor)
            .WithStatus(accountStatus)
            .Build();
        var tutorProfile = new TutorProfile { Id = Guid.NewGuid(), UserId = tutorUser.Id, User = tutorUser };

        var tutorApp = new TutorApplication { Id = Guid.NewGuid(), UserId = tutorUser.Id };
        if (appStatus == TutorApplicationStatus.Approved)
        {
            tutorApp.Approve(Guid.NewGuid());
        }
        else if (appStatus == TutorApplicationStatus.Rejected)
        {
            tutorApp.Reject("Rejection test", Guid.NewGuid());
        }

        var category = new Category { Id = Guid.NewGuid(), Name = "Math" };
        var subject = new Subject { Id = Guid.NewGuid(), Name = "Algebra", Category = category, IsActive = subjectActive };
        var tutorSubject = new TutorSubject
        {
            TutorProfileId = tutorProfile.Id,
            SubjectId = subject.Id,
            Subject = subject,
            IsActive = tutorSubjectActive
        };

        var service = new Service
        {
            Id = Guid.NewGuid(),
            TutorProfileId = tutorProfile.Id,
            TutorProfile = tutorProfile,
            SubjectId = subject.Id,
            Subject = subject,
            Title = "Math 10 lessons",
            Description = "Full package",
            TotalSessions = 10,
            SessionDurationMinutes = 60,
            Price = 3_500_000m
        }.WithStatus(serviceStatus);

        return (service, studentProfile, tutorProfile, studentUser, tutorUser, tutorApp, tutorSubject);
    }

    [Fact]
    public async Task Handle_WithPublishedService_CreatesHoldingBookingWithSnapshotTerms()
    {
        // Arrange
        var (service, studentProfile, tutorProfile, studentUser, _, tutorApp, tutorSubject) = CreateTestAggregate();
        var bookingsList = new List<Booking>();
        _currentUser.Set(studentUser.Id, UserRole.Student);

        _contextMock.Setup(c => c.StudentProfiles).Returns(MockDbSetHelper.CreateMockDbSet(new List<StudentProfile> { studentProfile }).Object);
        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { tutorApp }).Object);
        _contextMock.Setup(c => c.TutorSubjects).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorSubject> { tutorSubject }).Object);
        _contextMock.Setup(c => c.Bookings).Returns(MockDbSetHelper.CreateMockDbSet(bookingsList).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var command = new CreateBookingCommand(service.Id);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.ServiceId.Should().Be(service.Id);
        _transactionLock.Verify(l => l.LockRowAsync(
            _contextMock.Object,
            It.Is<FormattableString>(sql =>
                sql.Format.Contains("\"StudentProfiles\"") &&
                sql.Format.Contains("FOR UPDATE") &&
                sql.GetArguments().Contains(studentProfile.Id)),
            CancellationToken.None), Times.Once);
        _transactionLock.Verify(l => l.LockRowAsync(
            _contextMock.Object,
            It.Is<FormattableString>(sql =>
                sql.Format.Contains("\"Services\"") &&
                sql.Format.Contains("FOR SHARE") &&
                sql.GetArguments().Contains(service.Id)),
            CancellationToken.None), Times.Once);
        result.TotalPrice.Should().Be(3_500_000m);
        result.TotalSessions.Should().Be(10);
        result.SessionDurationMinutes.Should().Be(60);
        result.Status.Should().Be(BookingStatus.Holding);
        // Frozen clock (see ctor): holding = frozen now + 15m.
        result.HoldingExpiresAt.Should().Be(new DateTime(2026, 9, 6, 0, 15, 0, DateTimeKind.Utc));

        bookingsList.Should().HaveCount(1);
        bookingsList[0].ServiceId.Should().Be(service.Id);
        bookingsList[0].TotalPrice.Should().Be(3_500_000m);
        bookingsList[0].TotalSessions.Should().Be(10);
        bookingsList[0].Status.Should().Be(BookingStatus.Holding);
    }

    [Fact]
    public async Task Handle_WhenServiceNotFound_ThrowsNotFoundException()
    {
        // Arrange
        var studentUser = new UserBuilder().WithRole(UserRole.Student).Build();
        var studentProfile = new StudentProfile { Id = Guid.NewGuid(), UserId = studentUser.Id, User = studentUser };
        _currentUser.Set(studentUser.Id, UserRole.Student);

        _contextMock.Setup(c => c.StudentProfiles).Returns(MockDbSetHelper.CreateMockDbSet(new List<StudentProfile> { studentProfile }).Object);
        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service>()).Object);

        var command = new CreateBookingCommand(Guid.NewGuid());

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Handle_WhenServiceDraftOrUnpublished_ThrowsBadRequestException()
    {
        // Arrange
        var (service, studentProfile, _, studentUser, _, tutorApp, _) = CreateTestAggregate(serviceStatus: ServiceStatus.Draft);
        _currentUser.Set(studentUser.Id, UserRole.Student);

        _contextMock.Setup(c => c.StudentProfiles).Returns(MockDbSetHelper.CreateMockDbSet(new List<StudentProfile> { studentProfile }).Object);
        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { tutorApp }).Object);

        var command = new CreateBookingCommand(service.Id);

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<BadRequestException>();
        ex.Which.Errors.Should().Contain("Only published services can be booked.");
    }

    [Fact]
    public async Task Handle_WhenTutorNotApproved_ThrowsBadRequestException()
    {
        // Arrange
        var (service, studentProfile, _, studentUser, _, tutorApp, _) = CreateTestAggregate(appStatus: TutorApplicationStatus.Pending);
        _currentUser.Set(studentUser.Id, UserRole.Student);

        _contextMock.Setup(c => c.StudentProfiles).Returns(MockDbSetHelper.CreateMockDbSet(new List<StudentProfile> { studentProfile }).Object);
        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { tutorApp }).Object);

        var command = new CreateBookingCommand(service.Id);

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<BadRequestException>();
        ex.Which.Errors.Should().Contain("The tutor offering this service is not approved.");
    }

    [Fact]
    public async Task Handle_WhenTutorUserSuspended_ThrowsForbiddenException()
    {
        // Arrange
        var (service, studentProfile, _, studentUser, _, tutorApp, _) = CreateTestAggregate(accountStatus: AccountStatus.Suspended);
        _currentUser.Set(studentUser.Id, UserRole.Student);

        _contextMock.Setup(c => c.StudentProfiles).Returns(MockDbSetHelper.CreateMockDbSet(new List<StudentProfile> { studentProfile }).Object);
        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { tutorApp }).Object);

        var command = new CreateBookingCommand(service.Id);

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<ForbiddenException>();
    }

    [Fact]
    public async Task Handle_WhenStudentIsTutorThemselves_ThrowsBadRequestException()
    {
        // Arrange
        var (service, _, _, _, tutorUser, tutorApp, tutorSubject) = CreateTestAggregate();
        var tutorAsStudentProfile = new StudentProfile { Id = Guid.NewGuid(), UserId = tutorUser.Id, User = tutorUser };
        _currentUser.Set(tutorUser.Id, UserRole.Student);

        _contextMock.Setup(c => c.StudentProfiles).Returns(MockDbSetHelper.CreateMockDbSet(new List<StudentProfile> { tutorAsStudentProfile }).Object);
        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { tutorApp }).Object);
        _contextMock.Setup(c => c.TutorSubjects).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorSubject> { tutorSubject }).Object);

        var command = new CreateBookingCommand(service.Id); // Self-purchase attempt!

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        var ex = await act.Should().ThrowAsync<BadRequestException>();
        ex.Which.Errors.Should().Contain("Tutors cannot book their own services.");
    }

    [Fact]
    public async Task Handle_WhenTutorUserBanned_ThrowsForbiddenException()
    {
        // Arrange
        var (service, studentProfile, _, studentUser, _, tutorApp, _) = CreateTestAggregate(accountStatus: AccountStatus.Banned);
        _currentUser.Set(studentUser.Id, UserRole.Student);

        _contextMock.Setup(c => c.StudentProfiles).Returns(MockDbSetHelper.CreateMockDbSet(new List<StudentProfile> { studentProfile }).Object);
        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { tutorApp }).Object);

        var command = new CreateBookingCommand(service.Id);

        // Act
        var act = () => _handler.Handle(command, CancellationToken.None);

        // Assert
        await act.Should().ThrowAsync<ForbiddenException>();
    }

    [Fact]
    public async Task Handle_WhenUserNotRegisteredStudent_CreatesStudentProfileAndProceeds()
    {
        // Arrange - User has Student role but no StudentProfile record yet
        var (service, _, tutorProfile, _, _, tutorApp, tutorSubject) = CreateTestAggregate();
        var newUser = new UserBuilder().WithRole(UserRole.Student).Build();
        _currentUser.Set(newUser.Id, UserRole.Student);

        var studentProfilesList = new List<StudentProfile>();
        var bookingsList = new List<Booking>();

        _contextMock.Setup(c => c.StudentProfiles).Returns(MockDbSetHelper.CreateMockDbSet(studentProfilesList).Object);
        _contextMock.Setup(c => c.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { newUser }).Object);
        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { tutorApp }).Object);
        _contextMock.Setup(c => c.TutorSubjects).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorSubject> { tutorSubject }).Object);
        _contextMock.Setup(c => c.Bookings).Returns(MockDbSetHelper.CreateMockDbSet(bookingsList).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var command = new CreateBookingCommand(service.Id);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        studentProfilesList.Should().HaveCount(1);
        studentProfilesList[0].UserId.Should().Be(newUser.Id);
        bookingsList.Should().HaveCount(1);
        bookingsList[0].StudentProfileId.Should().Be(studentProfilesList[0].Id);
    }

    [Fact]
    public async Task Handle_WhenActiveHoldingBookingExists_ReturnsExistingBookingIdempotently()
    {
        // Arrange
        var (service, studentProfile, tutorProfile, studentUser, _, tutorApp, tutorSubject) = CreateTestAggregate();
        var existingBooking = new Booking
        {
            Id = Guid.NewGuid(),
            StudentProfileId = studentProfile.Id,
            TutorProfileId = tutorProfile.Id,
            TutorProfile = tutorProfile,
            SubjectId = service.SubjectId,
            Subject = service.Subject,
            ServiceId = service.Id,
            TotalPrice = service.Price,
            TotalSessions = service.TotalSessions,
            SessionDurationMinutes = service.SessionDurationMinutes,
            HoldingExpiresAt = new DateTime(2026, 9, 6, 0, 10, 0, DateTimeKind.Utc), // In the future (now is 00:00:00)
            CreatedAt = new DateTime(2026, 9, 5, 23, 55, 0, DateTimeKind.Utc)
        };

        var bookingsList = new List<Booking> { existingBooking };
        _currentUser.Set(studentUser.Id, UserRole.Student);

        _contextMock.Setup(c => c.StudentProfiles).Returns(MockDbSetHelper.CreateMockDbSet(new List<StudentProfile> { studentProfile }).Object);
        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { tutorApp }).Object);
        _contextMock.Setup(c => c.TutorSubjects).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorSubject> { tutorSubject }).Object);
        _contextMock.Setup(c => c.Bookings).Returns(MockDbSetHelper.CreateMockDbSet(bookingsList).Object);

        var command = new CreateBookingCommand(service.Id);

        // Act
        var result = await _handler.Handle(command, CancellationToken.None);

        // Assert: Returns the existing booking without saving a new one
        result.Should().NotBeNull();
        result.Id.Should().Be(existingBooking.Id);
        result.Status.Should().Be(BookingStatus.Holding);
        bookingsList.Should().HaveCount(1);
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
        _transactionLock.Verify(l => l.LockRowAsync(
            _contextMock.Object,
            It.Is<FormattableString>(sql => sql.Format.Contains("\"Services\"")),
            CancellationToken.None), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenSubjectIsInactive_ThrowsBadRequestException()
    {
        var (service, studentProfile, _, studentUser, _, tutorApp, tutorSubject) = CreateTestAggregate(subjectActive: false);
        _currentUser.Set(studentUser.Id, UserRole.Student);

        _contextMock.Setup(c => c.StudentProfiles).Returns(MockDbSetHelper.CreateMockDbSet(new List<StudentProfile> { studentProfile }).Object);
        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { tutorApp }).Object);
        _contextMock.Setup(c => c.TutorSubjects).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorSubject> { tutorSubject }).Object);

        var act = () => _handler.Handle(new CreateBookingCommand(service.Id), CancellationToken.None);

        var ex = await act.Should().ThrowAsync<BadRequestException>();
        ex.Which.Errors.Should().Contain(e => e.Contains("subject for this service is no longer active"));
    }

    [Fact]
    public async Task Handle_WhenTutorSubjectIsInactive_ThrowsBadRequestException()
    {
        var (service, studentProfile, _, studentUser, _, tutorApp, tutorSubject) = CreateTestAggregate(tutorSubjectActive: false);
        _currentUser.Set(studentUser.Id, UserRole.Student);

        _contextMock.Setup(c => c.StudentProfiles).Returns(MockDbSetHelper.CreateMockDbSet(new List<StudentProfile> { studentProfile }).Object);
        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { tutorApp }).Object);
        _contextMock.Setup(c => c.TutorSubjects).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorSubject> { tutorSubject }).Object);

        var act = () => _handler.Handle(new CreateBookingCommand(service.Id), CancellationToken.None);

        var ex = await act.Should().ThrowAsync<BadRequestException>();
        ex.Which.Errors.Should().Contain(e => e.Contains("no longer teaching the subject"));
    }

    [Fact]
    public void Validator_WhenServiceIdEmpty_FailsValidation()
    {
        var validator = new CreateBookingCommandValidator();
        var command = new CreateBookingCommand(Guid.Empty);
        var result = validator.Validate(command);
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.PropertyName == "ServiceId");
    }

    [Fact]
    public void Validator_WhenServiceIdValid_PassesValidation()
    {
        var validator = new CreateBookingCommandValidator();
        var command = new CreateBookingCommand(Guid.NewGuid());
        var result = validator.Validate(command);
        result.IsValid.Should().BeTrue();
    }
}
