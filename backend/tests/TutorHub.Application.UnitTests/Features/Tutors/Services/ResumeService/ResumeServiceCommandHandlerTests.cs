using FluentAssertions;
using Moq;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Services.ResumeService;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.UnitTests.Common.Builders;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Tutors.Services.ResumeService;

public class ResumeServiceCommandHandlerTests
{
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly StubCurrentUserService _currentUser = new();
    private readonly ResumeServiceCommandHandler _handler;

    public ResumeServiceCommandHandlerTests()
    {
        _handler = new ResumeServiceCommandHandler(_contextMock.Object, _currentUser);
    }

    private static (User User, TutorProfile TutorProfile, Service Service, TutorApplication ApprovedApp, TutorSubject TutorSubject)
        ArrangeService(
            ServiceStatus status,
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

        return (user, tutorProfile, service, approvedApp, tutorSubject);
    }

    [Fact]
    public async Task Handle_PausedService_ShouldResumeToPublished()
    {
        var (user, _, service, approvedApp, tutorSubject) = ArrangeService(ServiceStatus.Paused);

        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { approvedApp }).Object);
        _contextMock.Setup(c => c.TutorSubjects).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorSubject> { tutorSubject }).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        _currentUser.Set(user.Id, UserRole.Tutor);

        var result = await _handler.Handle(new ResumeServiceCommand(service.Id), CancellationToken.None);

        result.Should().NotBeNull();
        result.Status.Should().Be(ServiceStatus.Published.ToString());
        service.Status.Should().Be(ServiceStatus.Published);
        service.UpdatedAt.Should().NotBeNull();
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_PausedService_WhenSubjectIsInactive_ShouldThrowBadRequestException()
    {
        var (user, _, service, approvedApp, tutorSubject) = ArrangeService(ServiceStatus.Paused, subjectActive: false);

        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { approvedApp }).Object);
        _contextMock.Setup(c => c.TutorSubjects).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorSubject> { tutorSubject }).Object);
        _currentUser.Set(user.Id, UserRole.Tutor);

        var act = () => _handler.Handle(new ResumeServiceCommand(service.Id), CancellationToken.None);

        await act.Should().ThrowAsync<BadRequestException>();
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_PausedService_WhenTutorSubjectIsInactive_ShouldThrowBadRequestException()
    {
        var (user, _, service, approvedApp, tutorSubject) = ArrangeService(ServiceStatus.Paused, tutorSubjectActive: false);

        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { approvedApp }).Object);
        _contextMock.Setup(c => c.TutorSubjects).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorSubject> { tutorSubject }).Object);
        _currentUser.Set(user.Id, UserRole.Tutor);

        var act = () => _handler.Handle(new ResumeServiceCommand(service.Id), CancellationToken.None);

        await act.Should().ThrowAsync<BadRequestException>();
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_PausedService_WhenTutorAccountNotActive_ShouldThrowForbiddenException()
    {
        var (user, _, service, approvedApp, tutorSubject) = ArrangeService(ServiceStatus.Paused, accountStatus: AccountStatus.Suspended);

        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _contextMock.Setup(c => c.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { approvedApp }).Object);
        _contextMock.Setup(c => c.TutorSubjects).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorSubject> { tutorSubject }).Object);
        _currentUser.Set(user.Id, UserRole.Tutor);

        var act = () => _handler.Handle(new ResumeServiceCommand(service.Id), CancellationToken.None);

        await act.Should().ThrowAsync<ForbiddenException>();
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(ServiceStatus.Draft)]
    [InlineData(ServiceStatus.Published)]
    [InlineData(ServiceStatus.Unpublished)]
    [InlineData(ServiceStatus.SuspendedByAdmin)]
    public async Task Handle_NonPausedService_ShouldThrowInvalidOperationException(ServiceStatus status)
    {
        var (user, _, service, _, _) = ArrangeService(status);

        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _currentUser.Set(user.Id, UserRole.Tutor);

        var act = () => _handler.Handle(new ResumeServiceCommand(service.Id), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("Only a paused service can be resumed.*");
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_ServiceNotFound_ShouldThrowNotFoundException()
    {
        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service>()).Object);
        _currentUser.Set(Guid.NewGuid(), UserRole.Tutor);

        var act = () => _handler.Handle(new ResumeServiceCommand(Guid.NewGuid()), CancellationToken.None);

        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Handle_NotOwner_ShouldThrowForbiddenException()
    {
        var (_, _, service, _, _) = ArrangeService(ServiceStatus.Paused);

        _contextMock.Setup(c => c.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        _currentUser.Set(Guid.NewGuid(), UserRole.Tutor);

        var act = () => _handler.Handle(new ResumeServiceCommand(service.Id), CancellationToken.None);

        await act.Should().ThrowAsync<ForbiddenException>();
    }
}
