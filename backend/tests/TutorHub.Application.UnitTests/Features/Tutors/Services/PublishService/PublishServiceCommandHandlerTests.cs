using FluentAssertions;
using Moq;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Services.PublishService;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.UnitTests.Common.Builders;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Tutors.Services.PublishService;

public class PublishServiceCommandHandlerTests
{
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly StubCurrentUserService _currentUser = new();
    private readonly PublishServiceCommandHandler _handler;

    public PublishServiceCommandHandlerTests()
    {
        _handler = new PublishServiceCommandHandler(_contextMock.Object, _currentUser);
    }

    private static (User User, TutorProfile TutorProfile, Subject Subject, Service Service, TutorApplication ApprovedApp, TutorSubject TutorSubject)
        ArrangePublishable(
            ServiceStatus status = ServiceStatus.Draft,
            bool subjectActive = true,
            bool tutorSubjectActive = true,
            AccountStatus accountStatus = AccountStatus.Active)
    {
        var user = new UserBuilder().WithRole(UserRole.Tutor).WithStatus(accountStatus).Build();
        var tutorProfile = new TutorProfile { Id = Guid.NewGuid(), UserId = user.Id, User = user };
        var category = new Category { Id = Guid.NewGuid(), Name = "Mathematics" };
        var subject = new Subject { Id = Guid.NewGuid(), Name = "Algebra", CategoryId = category.Id, Category = category, IsActive = subjectActive };

        var service = new Service
        {
            Id = Guid.NewGuid(),
            TutorProfileId = tutorProfile.Id,
            TutorProfile = tutorProfile,
            SubjectId = subject.Id,
            Subject = subject,
            Title = "Algebra Masterclass",
            Description = "Full comprehensive course",
            TotalSessions = 10,
            SessionDurationMinutes = 60,
            Price = 3000000m
        }.WithStatus(status);

        var approvedApp = new TutorApplication { Id = Guid.NewGuid(), UserId = user.Id };
        approvedApp.Approve(Guid.NewGuid());

        var tutorSubject = new TutorSubject
        {
            TutorProfileId = tutorProfile.Id,
            SubjectId = subject.Id,
            Subject = subject,
            IsActive = tutorSubjectActive
        };

        return (user, tutorProfile, subject, service, approvedApp, tutorSubject);
    }

    [Fact]
    public async Task Handle_DraftService_ValidFields_ShouldPublish()
    {
        var (user, _, _, service, approvedApp, tutorSubject) = ArrangePublishable();

        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { approvedApp }).Object);
        _contextMock.Setup(c => c.TutorSubjects).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorSubject> { tutorSubject }).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        _currentUser.Set(user.Id, UserRole.Tutor);

        var result = await _handler.Handle(new PublishServiceCommand(service.Id), CancellationToken.None);

        result.Should().NotBeNull();
        result.Status.Should().Be(ServiceStatus.Published.ToString());
        service.Status.Should().Be(ServiceStatus.Published);
        service.UpdatedAt.Should().NotBeNull();
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_ServiceNotFound_ShouldThrowNotFoundException()
    {
        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service>()).Object);
        _currentUser.Set(Guid.NewGuid(), UserRole.Tutor);

        var act = () => _handler.Handle(new PublishServiceCommand(Guid.NewGuid()), CancellationToken.None);

        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Handle_NotOwner_ShouldThrowForbiddenException()
    {
        var (_, _, _, service, _, _) = ArrangePublishable();
        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _currentUser.Set(Guid.NewGuid(), UserRole.Tutor);

        var act = () => _handler.Handle(new PublishServiceCommand(service.Id), CancellationToken.None);

        var ex = await act.Should().ThrowAsync<ForbiddenException>();
        ex.Which.Errors.Should().Contain("You do not have permission to publish this service.");
    }

    [Fact]
    public async Task Handle_UserNotActive_ShouldThrowForbiddenException()
    {
        var (suspendedUser, _, _, service, _, _) = ArrangePublishable(accountStatus: AccountStatus.Suspended);
        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _currentUser.Set(suspendedUser.Id, UserRole.Tutor);

        var act = () => _handler.Handle(new PublishServiceCommand(service.Id), CancellationToken.None);

        var ex = await act.Should().ThrowAsync<ForbiddenException>();
        ex.Which.Errors.Should().Contain("Your user account is not active.");
    }

    [Fact]
    public async Task Handle_TutorNotApproved_ShouldThrowForbiddenException()
    {
        var (user, _, _, service, _, _) = ArrangePublishable();
        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication>()).Object);
        _currentUser.Set(user.Id, UserRole.Tutor);

        var act = () => _handler.Handle(new PublishServiceCommand(service.Id), CancellationToken.None);

        var ex = await act.Should().ThrowAsync<ForbiddenException>();
        ex.Which.Errors.Should().Contain("Only approved tutors can publish services.");
    }

    [Fact]
    public async Task Handle_WhenSubjectIsInactive_ShouldThrowBadRequestException()
    {
        var (user, _, _, service, approvedApp, tutorSubject) = ArrangePublishable(subjectActive: false);
        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { approvedApp }).Object);
        _contextMock.Setup(c => c.TutorSubjects).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorSubject> { tutorSubject }).Object);
        _currentUser.Set(user.Id, UserRole.Tutor);

        var act = () => _handler.Handle(new PublishServiceCommand(service.Id), CancellationToken.None);

        var ex = await act.Should().ThrowAsync<BadRequestException>();
        ex.Which.Errors.Should().Contain(e => e.Contains("subject is no longer active"));
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenTutorSubjectIsInactive_ShouldThrowBadRequestException()
    {
        var (user, _, _, service, approvedApp, tutorSubject) = ArrangePublishable(tutorSubjectActive: false);
        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { approvedApp }).Object);
        _contextMock.Setup(c => c.TutorSubjects).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorSubject> { tutorSubject }).Object);
        _currentUser.Set(user.Id, UserRole.Tutor);

        var act = () => _handler.Handle(new PublishServiceCommand(service.Id), CancellationToken.None);

        var ex = await act.Should().ThrowAsync<BadRequestException>();
        ex.Which.Errors.Should().Contain(e => e.Contains("teaching subjects list"));
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenSuspendedByAdmin_ShouldThrowInvalidOperationException()
    {
        var (user, _, _, service, approvedApp, tutorSubject) = ArrangePublishable(status: ServiceStatus.SuspendedByAdmin);
        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { approvedApp }).Object);
        _contextMock.Setup(c => c.TutorSubjects).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorSubject> { tutorSubject }).Object);
        _currentUser.Set(user.Id, UserRole.Tutor);

        var act = () => _handler.Handle(new PublishServiceCommand(service.Id), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*suspended by an administrator*");
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_AlreadyPublished_ShouldThrowInvalidOperationException()
    {
        var (user, _, _, service, approvedApp, tutorSubject) = ArrangePublishable(status: ServiceStatus.Published);
        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { approvedApp }).Object);
        _contextMock.Setup(c => c.TutorSubjects).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorSubject> { tutorSubject }).Object);
        _currentUser.Set(user.Id, UserRole.Tutor);

        var act = () => _handler.Handle(new PublishServiceCommand(service.Id), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Service is already published.");
    }
}
