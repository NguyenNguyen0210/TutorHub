using System.IdentityModel.Tokens.Jwt;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text.Json;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Moq;
using TutorHub.Api.Realtime;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Features.Conversations.DTOs;
using TutorHub.Application.Features.Notifications.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Authentication.Jwt;
using Xunit;

namespace TutorHub.Api.IntegrationTests;

public class HubRevocationTests : IntegrationTestBase
{
    public HubRevocationTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    [Theory]
    [InlineData(AccountStatus.Banned)]
    [InlineData(AccountStatus.Suspended)]
    public async Task InactiveAccount_IsRejectedBeforeWebSocketUpgrade_EvenWithUnexpiredJwt(AccountStatus targetStatus)
    {
        var (user, tutor, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var token = Scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(user, tutor.Id);

        if (targetStatus == AccountStatus.Banned) user.Ban();
        else user.Suspend();
        await Db.SaveChangesAsync();

        // 1. SignalR negotiate rejects non-active account with 401 Unauthorized.
        using var httpClient = Factory.CreateClient();
        httpClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        var negotiateResponse = await httpClient.PostAsync("/hubs/realtime/negotiate?negotiateVersion=1", null);
        negotiateResponse.StatusCode.Should().Be(System.Net.HttpStatusCode.Unauthorized);

        // 2. Direct WebSocket upgrade bypassing negotiate is also rejected before upgrade.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var wsClient = Factory.Server.CreateWebSocketClient();
        var connectAct = () => wsClient.ConnectAsync(
            new Uri($"ws://localhost/hubs/realtime?access_token={Uri.EscapeDataString(token)}"),
            timeout.Token);
        await connectAct.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task ConnectionWithExpiringJwt_IsClosedAutomaticallyBySignalR_WhenTokenExpires()
    {
        var (user, tutor, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var jwtOptions = Scope.ServiceProvider.GetRequiredService<IOptions<JwtOptions>>().Value;
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.Secret));
        var now = DateTime.UtcNow;
        var shortLivedToken = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: jwtOptions.Issuer,
            audience: jwtOptions.Audience,
            claims:
            [
                new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Role, user.Role.ToString()),
                new Claim("tutor_profile_id", tutor.Id.ToString())
            ],
            notBefore: now.AddSeconds(-1),
            expires: now.AddSeconds(2),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256)));

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var client = Factory.Server.CreateWebSocketClient();
        using var socket = await client.ConnectAsync(
            new Uri($"ws://localhost/hubs/realtime?access_token={Uri.EscapeDataString(shortLivedToken)}"),
            timeout.Token);
        await socket.SendAsync(
            Encoding.UTF8.GetBytes("{\"protocol\":\"json\",\"version\":1}\u001e"),
            WebSocketMessageType.Text,
            true,
            timeout.Token);

        var buffer = new byte[4096];
        var handshake = await socket.ReceiveAsync(buffer, timeout.Token);
        Encoding.UTF8.GetString(buffer, 0, handshake.Count).Should().Contain("{}");

        var closed = false;
        try
        {
            while (!closed)
            {
                var message = await socket.ReceiveAsync(buffer, timeout.Token);
                closed = message.MessageType == WebSocketMessageType.Close
                    || Encoding.UTF8.GetString(buffer, 0, message.Count).Contains("\"type\":7", StringComparison.Ordinal);
            }
        }
        catch (WebSocketException)
        {
            closed = true;
        }

        closed.Should().BeTrue("CloseOnAuthenticationExpiration must close the SignalR connection when the JWT expires");
    }
}

public class SignalRRealtimeDeliveryTests : IntegrationTestBase
{
    public SignalRRealtimeDeliveryTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public void Hub_UsesLocalConnections()
    {
        Scope.ServiceProvider.GetRequiredService<HubLifetimeManager<RealtimeHub>>()
            .Should().BeOfType<DefaultHubLifetimeManager<RealtimeHub>>();
    }

    [Fact]
    public async Task RealtimeHub_DeliversNotificationsAndInboxChangedToAllTabsOfTargetUser_AndNeverToOtherUsers()
    {
        var (userA, tutorA, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (userB, tutorB, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);

        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        var realtimeNotifier = Scope.ServiceProvider.GetRequiredService<IRealtimeNotifier>();

        var tokenA = jwt.GenerateAccessToken(userA, tutorA.Id);
        var tokenB = jwt.GenerateAccessToken(userB, tutorB.Id);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var tab1 = await TestSignalRClient.ConnectAsync(Factory, tokenA, cts.Token);
        await using var tab2 = await TestSignalRClient.ConnectAsync(Factory, tokenA, cts.Token);
        await using var otherUserTab = await TestSignalRClient.ConnectAsync(Factory, tokenB, cts.Token);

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
        await realtimeNotifier.SendRealtimeNotificationAsync(userA.Id, notificationForA, cts.Token);
        await realtimeNotifier.SendInboxChangedAsync(userA.Id, convId, cts.Token);
        await realtimeNotifier.SendRealtimeNotificationAsync(userB.Id, sentinelForB, cts.Token);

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
    public async Task RealtimeHub_DisconnectAndReconnect_ReceivesSubsequentNotifications()
    {
        var (user, tutor, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        var realtimeNotifier = Scope.ServiceProvider.GetRequiredService<IRealtimeNotifier>();
        var token = jwt.GenerateAccessToken(user, tutor.Id);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        var firstConnection = await TestSignalRClient.ConnectAsync(Factory, token, cts.Token);
        await firstConnection.DisconnectAsync(cts.Token);

        await using var reconnected = await TestSignalRClient.ConnectAsync(Factory, token, cts.Token);

        var afterReconnect = new NotificationDto
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Title = "After reconnect",
            Message = "Delivered via Clients.User",
            Type = "System",
            CreatedAt = DateTime.UtcNow
        };

        await realtimeNotifier.SendRealtimeNotificationAsync(user.Id, afterReconnect, cts.Token);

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
    public async Task RealtimeHub_DeliversChatMessagesToParticipantsWithoutGroupJoin_SurvivesReconnect_AndNeverLeaksToOutsider()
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
        var realtimeNotifier = Scope.ServiceProvider.GetRequiredService<IRealtimeNotifier>();

        var studentToken = jwt.GenerateAccessToken(studentUser, studentProfileId: student.Id);
        var tutorToken = jwt.GenerateAccessToken(tutorUser, tutorProfileId: tutor.Id);
        var outsiderToken = jwt.GenerateAccessToken(outsiderUser, tutorProfileId: outsiderTutor.Id);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var studentTab1 = await TestSignalRClient.ConnectAsync(Factory, studentToken, cts.Token);
        await using var studentTab2 = await TestSignalRClient.ConnectAsync(Factory, studentToken, cts.Token);
        await using var tutorTab = await TestSignalRClient.ConnectAsync(Factory, tutorToken, cts.Token);
        await using var outsiderTab = await TestSignalRClient.ConnectAsync(Factory, outsiderToken, cts.Token);

        // RealtimeHub is strictly server-push: removed client RPCs must fail.
        var joinError = await outsiderTab.InvokeAsync("JoinConversation", [conversation.Id], cts.Token);
        joinError.Should().NotBeNullOrWhiteSpace();
        var typingError = await outsiderTab.InvokeAsync("SendTyping", [conversation.Id], cts.Token);
        typingError.Should().NotBeNullOrWhiteSpace();

        // Messages reach all participant tabs via Clients.Users without any JoinConversation RPC.
        var firstMessage = new MessageDto
        {
            Id = Guid.NewGuid(),
            ConversationId = conversation.Id,
            SenderUserId = studentUser.Id,
            Content = "Hello tutor",
            CreatedAt = DateTime.UtcNow
        };
        await realtimeNotifier.SendMessageRealtimeAsync([studentUser.Id, tutorUser.Id], firstMessage, cts.Token);

        var outsiderSentinel = new NotificationDto
        {
            Id = Guid.NewGuid(),
            UserId = outsiderUser.Id,
            Title = "Outsider sentinel",
            Message = "No chat message leaked",
            Type = "System",
            CreatedAt = DateTime.UtcNow
        };
        await realtimeNotifier.SendRealtimeNotificationAsync(outsiderUser.Id, outsiderSentinel, cts.Token);

        using var studentTab1Msg = await studentTab1.ReadInvocationAsync("ReceiveMessage", cts.Token);
        studentTab1Msg.RootElement.GetProperty("arguments")[0].GetProperty("id").GetGuid().Should().Be(firstMessage.Id);
        using var studentTab2Msg = await studentTab2.ReadInvocationAsync("ReceiveMessage", cts.Token);
        studentTab2Msg.RootElement.GetProperty("arguments")[0].GetProperty("id").GetGuid().Should().Be(firstMessage.Id);
        using var tutorMsg = await tutorTab.ReadInvocationAsync("ReceiveMessage", cts.Token);
        tutorMsg.RootElement.GetProperty("arguments")[0].GetProperty("id").GetGuid().Should().Be(firstMessage.Id);

        // Outsider's first frame is its own sentinel, proving ReceiveMessage never leaks to non-participants.
        using var outsiderFirst = await outsiderTab.ReadNextNonPingAsync(cts.Token);
        outsiderFirst.RootElement.GetProperty("target").GetString().Should().Be("ReceiveNotification");
        outsiderFirst.RootElement.GetProperty("arguments")[0].GetProperty("id").GetGuid().Should().Be(outsiderSentinel.Id);

        // After disconnect and reconnect, participant receives new messages immediately without re-joining any group.
        await studentTab1.DisconnectAsync(cts.Token);
        await using var reconnectedStudentTab = await TestSignalRClient.ConnectAsync(Factory, studentToken, cts.Token);

        var secondMessage = new MessageDto
        {
            Id = Guid.NewGuid(),
            ConversationId = conversation.Id,
            SenderUserId = tutorUser.Id,
            Content = "Welcome back",
            CreatedAt = DateTime.UtcNow
        };
        await realtimeNotifier.SendMessageRealtimeAsync([tutorUser.Id, studentUser.Id], secondMessage, cts.Token);

        using var reconnectedMsg = await reconnectedStudentTab.ReadInvocationAsync("ReceiveMessage", cts.Token);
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
            string accessToken,
            CancellationToken ct)
        {
            var client = factory.Server.CreateWebSocketClient();
            var socket = await client.ConnectAsync(
                new Uri($"ws://localhost/hubs/realtime?access_token={Uri.EscapeDataString(accessToken)}"),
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

public class SignalRServiceTests
{
    private readonly Mock<IHubContext<RealtimeHub, IRealtimeClient>> _hubMock = new();
    private readonly Mock<IHubClients<IRealtimeClient>> _clientsMock = new();
    private readonly Mock<IRealtimeClient> _clientMock = new();

    public SignalRServiceTests()
    {
        _hubMock.Setup(h => h.Clients).Returns(_clientsMock.Object);
        _clientsMock.Setup(c => c.User(It.IsAny<string>())).Returns(_clientMock.Object);
        _clientsMock.Setup(c => c.Users(It.IsAny<IReadOnlyList<string>>())).Returns(_clientMock.Object);
    }

    [Fact]
    public async Task SignalRNotifier_SendRealtimeNotificationAsync_PushesViaClientsUser()
    {
        var loggerMock = new Mock<ILogger<SignalRNotifier>>();
        var service = new SignalRNotifier(_hubMock.Object, loggerMock.Object);
        var userId = Guid.NewGuid();
        var dto = new NotificationDto { Id = Guid.NewGuid(), UserId = userId, Title = "Test" };

        await service.SendRealtimeNotificationAsync(userId, dto, CancellationToken.None);

        _clientsMock.Verify(c => c.User(userId.ToString()), Times.Once);
        _clientsMock.Verify(c => c.Group(It.IsAny<string>()), Times.Never);
        _clientMock.Verify(c => c.ReceiveNotification(dto), Times.Once);
    }

    [Fact]
    public async Task SignalRNotifier_SendInboxChangedAsync_PushesViaClientsUser()
    {
        var loggerMock = new Mock<ILogger<SignalRNotifier>>();
        var service = new SignalRNotifier(_hubMock.Object, loggerMock.Object);
        var userId = Guid.NewGuid();
        var conversationId = Guid.NewGuid();

        await service.SendInboxChangedAsync(userId, conversationId, CancellationToken.None);

        _clientsMock.Verify(c => c.User(userId.ToString()), Times.Once);
        _clientsMock.Verify(c => c.Group(It.IsAny<string>()), Times.Never);
        _clientMock.Verify(c => c.InboxChanged(conversationId), Times.Once);
    }

    [Fact]
    public async Task SignalRNotifier_SendMessageRealtimeAsync_PushesViaClientsUsersWithDeduplicatedParticipants()
    {
        var loggerMock = new Mock<ILogger<SignalRNotifier>>();
        var service = new SignalRNotifier(_hubMock.Object, loggerMock.Object);
        var studentId = Guid.NewGuid();
        var tutorId = Guid.NewGuid();
        var message = new MessageDto { Id = Guid.NewGuid(), ConversationId = Guid.NewGuid(), Content = "Hello" };

        await service.SendMessageRealtimeAsync([studentId, tutorId, studentId, Guid.Empty], message, CancellationToken.None);

        _clientsMock.Verify(
            c => c.Users(It.Is<IReadOnlyList<string>>(ids =>
                ids.Count == 2 &&
                ids.Contains(studentId.ToString()) &&
                ids.Contains(tutorId.ToString()))),
            Times.Once);
        _clientsMock.Verify(c => c.Group(It.IsAny<string>()), Times.Never);
        _clientMock.Verify(c => c.ReceiveMessage(message), Times.Once);
    }
}
