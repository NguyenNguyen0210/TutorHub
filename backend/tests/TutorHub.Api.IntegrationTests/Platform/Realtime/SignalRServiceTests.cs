using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Moq;
using TutorHub.Api.Realtime;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Features.Conversations.DTOs;
using TutorHub.Application.Features.Notifications.DTOs;
using Xunit;

namespace TutorHub.Api.IntegrationTests;

public class SignalRServiceTests
{
    private readonly Mock<IHubContext<NotificationHub, INotificationClient>> _notificationHubMock = new();
    private readonly Mock<IHubContext<ChatHub, IChatClient>> _chatHubMock = new();
    private readonly Mock<IHubClients<INotificationClient>> _notificationClientsMock = new();
    private readonly Mock<IHubClients<IChatClient>> _chatClientsMock = new();
    private readonly Mock<INotificationClient> _notificationClientMock = new();
    private readonly Mock<IChatClient> _chatClientMock = new();

    public SignalRServiceTests()
    {
        _notificationHubMock.Setup(h => h.Clients).Returns(_notificationClientsMock.Object);
        _notificationClientsMock.Setup(c => c.User(It.IsAny<string>())).Returns(_notificationClientMock.Object);

        _chatHubMock.Setup(h => h.Clients).Returns(_chatClientsMock.Object);
        _chatClientsMock.Setup(c => c.Group(It.IsAny<string>())).Returns(_chatClientMock.Object);
    }

    [Fact]
    public async Task SignalRNotificationService_SendRealtimeNotificationAsync_PushesViaClientsUser()
    {
        var loggerMock = new Mock<ILogger<SignalRNotificationService>>();
        var service = new SignalRNotificationService(_notificationHubMock.Object, loggerMock.Object);
        var userId = Guid.NewGuid();
        var dto = new NotificationDto { Id = Guid.NewGuid(), UserId = userId, Title = "Test" };

        await service.SendRealtimeNotificationAsync(userId, dto, CancellationToken.None);

        _notificationClientsMock.Verify(c => c.User(userId.ToString()), Times.Once);
        _notificationClientsMock.Verify(c => c.Group(It.IsAny<string>()), Times.Never);
        _notificationClientMock.Verify(c => c.ReceiveNotification(dto), Times.Once);
    }

    [Fact]
    public async Task SignalRNotificationService_SendInboxChangedAsync_PushesViaClientsUser()
    {
        var loggerMock = new Mock<ILogger<SignalRNotificationService>>();
        var service = new SignalRNotificationService(_notificationHubMock.Object, loggerMock.Object);
        var userId = Guid.NewGuid();
        var conversationId = Guid.NewGuid();

        await service.SendInboxChangedAsync(userId, conversationId, CancellationToken.None);

        _notificationClientsMock.Verify(c => c.User(userId.ToString()), Times.Once);
        _notificationClientsMock.Verify(c => c.Group(It.IsAny<string>()), Times.Never);
        _notificationClientMock.Verify(c => c.InboxChanged(conversationId), Times.Once);
    }

    [Fact]
    public async Task SignalRChatNotificationService_SendMessageRealtimeAsync_PushesToConversationGroup()
    {
        var loggerMock = new Mock<ILogger<SignalRChatNotificationService>>();
        var service = new SignalRChatNotificationService(_chatHubMock.Object, loggerMock.Object);
        var conversationId = Guid.NewGuid();
        var message = new MessageDto { Id = Guid.NewGuid(), ConversationId = conversationId, Content = "Hello" };

        await service.SendMessageRealtimeAsync(conversationId, message, CancellationToken.None);

        _chatClientsMock.Verify(c => c.Group($"conversation_{conversationId}"), Times.Once);
        _chatClientMock.Verify(c => c.ReceiveMessage(message), Times.Once);
    }
}
