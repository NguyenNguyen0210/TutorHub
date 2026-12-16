using FluentAssertions;
using Moq;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Conversations.MarkConversationAsRead;
using TutorHub.Application.UnitTests.TestHelpers;
using TutorHub.Domain.Entities;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Conversations;

public class MarkConversationAsReadCommandHandlerTests
{
    private readonly Mock<IAppDbContext> _dbContextMock = new();
    private readonly Mock<ICurrentUserService> _currentUserServiceMock = new();

    [Fact]
    public async Task Handle_WhenUnauthenticated_ThrowsUnauthorizedException()
    {
        _currentUserServiceMock.Setup(c => c.IsAuthenticated).Returns(false);
        var handler = new MarkConversationAsReadCommandHandler(_dbContextMock.Object, StubClock.Instance, _currentUserServiceMock.Object);

        var act = () => handler.Handle(new MarkConversationAsReadCommand(Guid.NewGuid()), CancellationToken.None);
        await act.Should().ThrowAsync<UnauthorizedException>();
    }

    [Fact]
    public async Task Handle_WhenUserIsNotParticipant_ThrowsForbiddenException()
    {
        var studentUserId = Guid.NewGuid();
        var tutorUserId = Guid.NewGuid();
        var outsiderUserId = Guid.NewGuid();

        var studentProfile = new StudentProfile { Id = Guid.NewGuid(), UserId = studentUserId };
        var tutorProfile = new TutorProfile { Id = Guid.NewGuid(), UserId = tutorUserId };
        var conversation = new Conversation
        {
            Id = Guid.NewGuid(),
            StudentProfileId = studentProfile.Id,
            StudentProfile = studentProfile,
            TutorProfileId = tutorProfile.Id,
            TutorProfile = tutorProfile
        };

        _currentUserServiceMock.Setup(c => c.IsAuthenticated).Returns(true);
        _currentUserServiceMock.Setup(c => c.UserId).Returns(outsiderUserId);
        _dbContextMock.Setup(c => c.Conversations).Returns(MockDbSetHelper.CreateMockDbSet(new List<Conversation> { conversation }).Object);

        var handler = new MarkConversationAsReadCommandHandler(_dbContextMock.Object, StubClock.Instance, _currentUserServiceMock.Object);
        var act = () => handler.Handle(new MarkConversationAsReadCommand(conversation.Id), CancellationToken.None);
        await act.Should().ThrowAsync<ForbiddenException>();
    }
}
