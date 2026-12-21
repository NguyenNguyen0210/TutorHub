using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Api.Realtime;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Features.Conversations.DTOs;
using TutorHub.Application.Features.Notifications.DTOs;
using TutorHub.Domain.Entities;

namespace TutorHub.Api.IntegrationTests;

public class SignalRRealtimeDeliveryTests : IntegrationTestBase
{
    public SignalRRealtimeDeliveryTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public void Hubs_UseLocalConnections()
    {
        Scope.ServiceProvider.GetRequiredService<HubLifetimeManager<ChatHub>>()
            .Should().BeOfType<DefaultHubLifetimeManager<ChatHub>>();
        Scope.ServiceProvider.GetRequiredService<HubLifetimeManager<NotificationHub>>()
            .Should().BeOfType<DefaultHubLifetimeManager<NotificationHub>>();
    }

    [Fact]
    public async Task NotificationHub_DeliversToAllTabsOfTargetUser_AndNeverToOtherUsers()
    {
        var (userA, tutorA, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (userB, tutorB, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);

        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        var notificationService = Scope.ServiceProvider.GetRequiredService<IRealtimeNotifier>();

        var tokenA = jwt.GenerateAccessToken(userA, tutorA.Id);
        var tokenB = jwt.GenerateAccessToken(userB, tutorB.Id);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var tab1 = await TestSignalRClient.ConnectAsync(Factory, "notifications", tokenA, cts.Token);
        await using var tab2 = await TestSignalRClient.ConnectAsync(Factory, "notifications", tokenA, cts.Token);
        await using var otherUserTab = await TestSignalRClient.ConnectAsync(Factory, "notifications", tokenB, cts.Token);

        var notificationForA = new NotificationDto
        {
            Id = Guid.NewGuid(),
            UserId = userA.Id,
            Title = "New booking",
            Message = "Student booked a course",
            Type = "BookingConfirmed",
            CreatedAt = DateTime.UtcNow
        };
        var sentinelForB = new NotificationDto
        {
            Id = Guid.NewGuid(),
            UserId = userB.Id,
            Title = "Sentinel for B",
            Message = "Only user B should see this",
            Type = "System",
            CreatedAt = DateTime.UtcNow
        };

        var convId = Guid.NewGuid();
        await notificationService.SendRealtimeNotificationAsync(userA.Id, notificationForA, cts.Token);
        await notificationService.SendInboxChangedAsync(userA.Id, convId, cts.Token);
        await notificationService.SendRealtimeNotificationAsync(userB.Id, sentinelForB, cts.Token);

        // Both tabs of User A receive the notification and InboxChanged event.
        using var tab1Notification = await tab1.ReadInvocationAsync("ReceiveNotification", cts.Token);
        tab1Notification.RootElement.GetProperty("arguments")[0].GetProperty("id").GetGuid().Should().Be(notificationForA.Id);
        using var tab1Inbox = await tab1.ReadInvocationAsync("InboxChanged", cts.Token);
        tab1Inbox.RootElement.GetProperty("arguments")[0].GetGuid().Should().Be(convId);

        using var tab2Notification = await tab2.ReadInvocationAsync("ReceiveNotification", cts.Token);
        tab2Notification.RootElement.GetProperty("arguments")[0].GetProperty("id").GetGuid().Should().Be(notificationForA.Id);
        using var tab2Inbox = await tab2.ReadInvocationAsync("InboxChanged", cts.Token);
        tab2Inbox.RootElement.GetProperty("arguments")[0].GetGuid().Should().Be(convId);

        // User B's very first invocation must be its own sentinel, proving User A's events were not leaked.
        using var userBFirst = await otherUserTab.ReadNextNonPingAsync(cts.Token);
        userBFirst.RootElement.GetProperty("target").GetString().Should().Be("ReceiveNotification");
        userBFirst.RootElement.GetProperty("arguments")[0].GetProperty("id").GetGuid().Should().Be(sentinelForB.Id);
    }

    [Fact]
    public async Task NotificationHub_DisconnectAndReconnect_ReceivesSubsequentNotifications()
    {
        var (user, tutor, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        var notificationService = Scope.ServiceProvider.GetRequiredService<IRealtimeNotifier>();
        var token = jwt.GenerateAccessToken(user, tutor.Id);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        var firstConnection = await TestSignalRClient.ConnectAsync(Factory, "notifications", token, cts.Token);
        await firstConnection.DisconnectAsync(cts.Token);

        await using var reconnected = await TestSignalRClient.ConnectAsync(Factory, "notifications", token, cts.Token);

        var afterReconnect = new NotificationDto
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Title = "After reconnect",
            Message = "Delivered via Clients.User",
            Type = "System",
            CreatedAt = DateTime.UtcNow
        };

        await notificationService.SendRealtimeNotificationAsync(user.Id, afterReconnect, cts.Token);

        using var frame = await reconnected.ReadInvocationAsync("ReceiveNotification", cts.Token);
        frame.RootElement.GetProperty("arguments")[0].GetProperty("id").GetGuid().Should().Be(afterReconnect.Id);
    }

    [Fact]
    public void SignalR_UsesFrameworkDefaultUserIdProvider()
    {
        var provider = Scope.ServiceProvider.GetRequiredService<IUserIdProvider>();
        provider.Should().BeOfType<DefaultUserIdProvider>();
    }

    [Fact]
    public async Task ChatHub_ConversationGroups_AuthorizationTypingAndReconnect_WorkEndToEnd()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, student, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var (outsiderUser, outsiderTutor, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);

        var conversation = new Conversation
        {
            Id = Guid.NewGuid(),
            StudentProfileId = student.Id,
            TutorProfileId = tutor.Id,
            CreatedAt = DateTime.UtcNow
        };
        Db.Conversations.Add(conversation);
        await Db.SaveChangesAsync();

        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        var chatNotificationService = Scope.ServiceProvider.GetRequiredService<IChatNotificationService>();

        var studentToken = jwt.GenerateAccessToken(studentUser, studentProfileId: student.Id);
        var tutorToken = jwt.GenerateAccessToken(tutorUser, tutorProfileId: tutor.Id);
        var outsiderToken = jwt.GenerateAccessToken(outsiderUser, tutorProfileId: outsiderTutor.Id);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var studentHub = await TestSignalRClient.ConnectAsync(Factory, "chat", studentToken, cts.Token);
        await using var tutorHub = await TestSignalRClient.ConnectAsync(Factory, "chat", tutorToken, cts.Token);
        await using var outsiderHub = await TestSignalRClient.ConnectAsync(Factory, "chat", outsiderToken, cts.Token);

        // Outsider is rejected on both JoinConversation and SendTyping (anti-IDOR).
        var outsiderJoinError = await outsiderHub.InvokeAsync("JoinConversation", [conversation.Id], cts.Token);
        outsiderJoinError.Should().Contain("do not have access");

        var outsiderTypingError = await outsiderHub.InvokeAsync("SendTyping", [conversation.Id], cts.Token);
        outsiderTypingError.Should().Contain("do not have access");

        // Participants join the conversation group.
        (await studentHub.InvokeAsync("JoinConversation", [conversation.Id], cts.Token)).Should().BeNull();
        (await tutorHub.InvokeAsync("JoinConversation", [conversation.Id], cts.Token)).Should().BeNull();

        // Typing indicator reaches the other participant in the conversation group.
        (await studentHub.InvokeAsync("SendTyping", [conversation.Id], cts.Token)).Should().BeNull();
        using var typingFrame = await tutorHub.ReadInvocationAsync("UserTyping", cts.Token);
        typingFrame.RootElement.GetProperty("arguments")[0].GetGuid().Should().Be(conversation.Id);
        typingFrame.RootElement.GetProperty("arguments")[1].GetGuid().Should().Be(studentUser.Id);

        // Chat message broadcast reaches both participants.
        var firstMessage = new MessageDto
        {
            Id = Guid.NewGuid(),
            ConversationId = conversation.Id,
            SenderUserId = studentUser.Id,
            Content = "Hello tutor",
            CreatedAt = DateTime.UtcNow
        };
        await chatNotificationService.SendMessageRealtimeAsync(conversation.Id, firstMessage, cts.Token);

        using var studentMsg = await studentHub.ReadInvocationAsync("ReceiveMessage", cts.Token);
        studentMsg.RootElement.GetProperty("arguments")[0].GetProperty("id").GetGuid().Should().Be(firstMessage.Id);
        using var tutorMsg = await tutorHub.ReadInvocationAsync("ReceiveMessage", cts.Token);
        tutorMsg.RootElement.GetProperty("arguments")[0].GetProperty("id").GetGuid().Should().Be(firstMessage.Id);

        // Disconnect and reconnect flow: after rejoining, participant receives new messages.
        await studentHub.DisconnectAsync(cts.Token);
        await using var reconnectedStudentHub = await TestSignalRClient.ConnectAsync(Factory, "chat", studentToken, cts.Token);
        (await reconnectedStudentHub.InvokeAsync("JoinConversation", [conversation.Id], cts.Token)).Should().BeNull();

        var secondMessage = new MessageDto
        {
            Id = Guid.NewGuid(),
            ConversationId = conversation.Id,
            SenderUserId = tutorUser.Id,
            Content = "Welcome back",
            CreatedAt = DateTime.UtcNow
        };
        await chatNotificationService.SendMessageRealtimeAsync(conversation.Id, secondMessage, cts.Token);

        using var reconnectedMsg = await reconnectedStudentHub.ReadInvocationAsync("ReceiveMessage", cts.Token);
        reconnectedMsg.RootElement.GetProperty("arguments")[0].GetProperty("id").GetGuid().Should().Be(secondMessage.Id);
    }

    internal sealed class TestSignalRClient : IAsyncDisposable
    {
        private const char RecordSeparator = '\u001e';
        private readonly WebSocket _socket;
        private readonly Queue<string> _bufferedFrames = new();
        private readonly StringBuilder _partialFrame = new();
        private int _invocationSeq;
        private bool _disposed;

        private TestSignalRClient(WebSocket socket) => _socket = socket;

        public static async Task<TestSignalRClient> ConnectAsync(
            IntegrationWebApplicationFactory factory,
            string hub,
            string accessToken,
            CancellationToken ct)
        {
            var client = factory.Server.CreateWebSocketClient();
            var socket = await client.ConnectAsync(
                new Uri($"ws://localhost/hubs/{hub}?access_token={Uri.EscapeDataString(accessToken)}"),
                ct);
            var wrapper = new TestSignalRClient(socket);
            await wrapper.SendRawAsync("{\"protocol\":\"json\",\"version\":1}", ct);
            using var handshake = await wrapper.ReadRawFrameAsync(ct);
            handshake.RootElement.TryGetProperty("error", out _).Should().BeFalse();
            return wrapper;
        }

        public async Task<string?> InvokeAsync(string target, object[] arguments, CancellationToken ct)
        {
            var invocationId = Interlocked.Increment(ref _invocationSeq).ToString();
            var payload = JsonSerializer.Serialize(new
            {
                type = 1,
                invocationId,
                target,
                arguments
            });
            await SendRawAsync(payload, ct);

            while (true)
            {
                using var frame = await ReadNextNonPingAsync(ct);
                if (frame.RootElement.TryGetProperty("type", out var typeProp) &&
                    typeProp.GetInt32() == 3 &&
                    frame.RootElement.TryGetProperty("invocationId", out var idProp) &&
                    idProp.GetString() == invocationId)
                {
                    return frame.RootElement.TryGetProperty("error", out var errProp)
                        ? errProp.GetString()
                        : null;
                }
            }
        }

        public async Task<JsonDocument> ReadInvocationAsync(string expectedTarget, CancellationToken ct)
        {
            while (true)
            {
                var frame = await ReadNextNonPingAsync(ct);
                if (frame.RootElement.TryGetProperty("type", out var typeProp) &&
                    typeProp.GetInt32() == 1 &&
                    frame.RootElement.TryGetProperty("target", out var targetProp) &&
                    targetProp.GetString() == expectedTarget)
                {
                    return frame;
                }

                frame.Dispose();
            }
        }

        public async Task<JsonDocument> ReadNextNonPingAsync(CancellationToken ct)
        {
            while (true)
            {
                var frame = await ReadRawFrameAsync(ct);
                if (frame.RootElement.TryGetProperty("type", out var typeProp) && typeProp.GetInt32() == 6)
                {
                    frame.Dispose();
                    continue;
                }

                return frame;
            }
        }

        public async Task DisconnectAsync(CancellationToken ct)
        {
            if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Test disconnect", ct);
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Done", closeCts.Token);
                }
            }
            catch
            {
                // Ignore transport errors during test teardown.
            }
            finally
            {
                _socket.Dispose();
            }
        }

        private Task SendRawAsync(string json, CancellationToken ct)
        {
            var bytes = Encoding.UTF8.GetBytes(json + RecordSeparator);
            return _socket.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
        }

        private async Task<JsonDocument> ReadRawFrameAsync(CancellationToken ct)
        {
            while (_bufferedFrames.Count == 0)
            {
                var buffer = new byte[8192];
                var result = await _socket.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    throw new InvalidOperationException("WebSocket closed before expected SignalR frame arrived.");
                }

                _partialFrame.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                var accumulated = _partialFrame.ToString();
                var parts = accumulated.Split(RecordSeparator);
                for (var i = 0; i < parts.Length - 1; i++)
                {
                    if (!string.IsNullOrWhiteSpace(parts[i]))
                    {
                        _bufferedFrames.Enqueue(parts[i]);
                    }
                }

                _partialFrame.Clear();
                _partialFrame.Append(parts[^1]);
            }

            return JsonDocument.Parse(_bufferedFrames.Dequeue());
        }
    }
}
