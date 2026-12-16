using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using TutorHub.Api.Realtime;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Conversations.DTOs;
using TutorHub.Application.Features.Conversations.GetOrCreateConversation;
using TutorHub.Application.Features.Conversations.GetUnreadConversationCount;
using TutorHub.Application.Features.Conversations.MarkConversationAsRead;
using TutorHub.Application.Features.Conversations.SendMessage;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

public class ConversationPipelineIntegrationTests : IntegrationTestBase
{
    public ConversationPipelineIntegrationTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    private static ChatHub CreateHubForUser(
        TutorHub.Application.Abstractions.Persistence.IAppDbContext db,
        Guid userId,
        UserRole role)
    {
        var hub = new ChatHub(db, NullLogger<ChatHub>.Instance);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                new Claim(ClaimTypes.Role, role.ToString())
            ],
            "Bearer"));

        var contextMock = new Mock<HubCallerContext>();
        contextMock.SetupGet(c => c.User).Returns(principal);
        contextMock.SetupGet(c => c.UserIdentifier).Returns(userId.ToString());
        contextMock.SetupGet(c => c.ConnectionId).Returns($"conn-{Guid.NewGuid():N}");

        var groupsMock = new Mock<IGroupManager>();
        var clientProxyMock = new Mock<IChatClient>();
        var clientsMock = new Mock<IHubCallerClients<IChatClient>>();
        clientsMock.Setup(c => c.OthersInGroup(It.IsAny<string>())).Returns(clientProxyMock.Object);

        hub.Context = contextMock.Object;
        hub.Groups = groupsMock.Object;
        hub.Clients = clientsMock.Object;
        return hub;
    }

    [Fact]
    public async Task ChatHub_AdminAndNonParticipant_AreDeniedJoinAndTyping_WhileParticipantSucceeds()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var (outsiderUser, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var conv = await SendAsync(new GetOrCreateConversationCommand(tutorUser.Id));

        var adminHub = CreateHubForUser(Db, admin.Id, UserRole.Admin);
        var outsiderHub = CreateHubForUser(Db, outsiderUser.Id, UserRole.Tutor);
        var studentHub = CreateHubForUser(Db, studentUser.Id, UserRole.Student);

        var actAdminJoin = () => adminHub.JoinConversation(conv.Id);
        var actAdminTyping = () => adminHub.SendTyping(conv.Id);
        var actOutsiderJoin = () => outsiderHub.JoinConversation(conv.Id);

        await actAdminJoin.Should().ThrowAsync<HubException>();
        await actAdminTyping.Should().ThrowAsync<HubException>();
        await actOutsiderJoin.Should().ThrowAsync<HubException>();

        await studentHub.JoinConversation(conv.Id);
        await studentHub.SendTyping(conv.Id);
    }

    [Fact]
    public async Task DownloadAttachment_ParticipantAllowedWithSecurityHeaders_AdminDenied()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var conv = await SendAsync(new GetOrCreateConversationCommand(tutorUser.Id));

        var fileStorage = Scope.ServiceProvider.GetRequiredService<IFileStorage>();
        await using var contentStream = new MemoryStream(Encoding.UTF8.GetBytes("hello attachment"));
        var storageKey = await fileStorage.SaveAsync(contentStream, "lesson-notes.txt", "text/plain");

        Db.ConversationAttachments.Add(new ConversationAttachment
        {
            StorageKey = storageKey,
            ConversationId = conv.Id,
            UploadedByUserId = studentUser.Id,
            FileName = "Bai-giang-tuan-1.txt",
            ContentType = "text/plain",
            Size = 16,
            CreatedAt = DateTime.UtcNow
        });
        await Db.SaveChangesAsync();

        await SendAsync(new SendMessageCommand(conv.Id, "Gui tai lieu", storageKey));

        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();

        // Participant (tutor) downloads with private/no-store, nosniff, and DB FileName
        using var tutorClient = Factory.CreateClient();
        tutorClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(tutorUser, tutor.Id));
        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        var tutorResponse = await tutorClient.GetAsync($"/api/v1/conversations/{conv.Id}/messages/attachments/{Uri.EscapeDataString(storageKey)}");

        tutorResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        tutorResponse.Headers.CacheControl?.ToString().Should().Contain("no-store").And.Contain("private");
        tutorResponse.Headers.TryGetValues("X-Content-Type-Options", out var nosniff).Should().BeTrue();
        nosniff.Should().Contain("nosniff");
        var fileName = tutorResponse.Content.Headers.ContentDisposition?.FileNameStar
            ?? tutorResponse.Content.Headers.ContentDisposition?.FileName;
        fileName.Should().Contain("Bai-giang-tuan-1.txt");

        // Admin is denied on normal DownloadAttachment endpoint (must use Investigation API)
        using var adminClient = Factory.CreateClient();
        adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(admin));
        SetCurrentUser(admin.Id, UserRole.Admin);
        var adminResponse = await adminClient.GetAsync($"/api/v1/conversations/{conv.Id}/messages/attachments/{Uri.EscapeDataString(storageKey)}");
        adminResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task UnreadConversationCount_MarkAsReadBoundedByLastReadMessageId_AndSendMessageTriggersInboxChanged()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var (tutorUser2, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var conv1 = await SendAsync(new GetOrCreateConversationCommand(tutorUser.Id));
        var conv2 = await SendAsync(new GetOrCreateConversationCommand(tutorUser2.Id));

        // Verify SendMessage pushes both ReceiveMessage (group) and InboxChanged (recipient user)
        var chatNotifMock = new Mock<IChatNotificationService>();
        var notifMock = new Mock<INotificationService>();
        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        var sendHandler = new SendMessageCommandHandler(
            Db,
            StubIntegrationClock.Instance,
            Factory.CurrentUser,
            Scope.ServiceProvider.GetRequiredService<TutorHub.Application.Abstractions.Concurrency.ITransactionLock>(),
            chatNotifMock.Object,
            notifMock.Object);

        var m1 = await sendHandler.Handle(new SendMessageCommand(conv1.Id, "Msg 1"), CancellationToken.None);
        var m2 = await sendHandler.Handle(new SendMessageCommand(conv1.Id, "Msg 2"), CancellationToken.None);

        chatNotifMock.Verify(c => c.SendMessageRealtimeAsync(conv1.Id, It.Is<MessageDto>(m => m.Id == m1.Id), It.IsAny<CancellationToken>()), Times.Once);
        notifMock.Verify(n => n.SendInboxChangedAsync(studentUser.Id, conv1.Id, It.IsAny<CancellationToken>()), Times.Exactly(2));

        SetCurrentUser(tutorUser2.Id, UserRole.Tutor);
        await SendAsync(new SendMessageCommand(conv2.Id, "Msg from tutor 2"));

        // Student sees 2 distinct unread conversations via Query & HTTP endpoint
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var count = await SendAsync(new GetUnreadConversationCountQuery());
        count.Should().Be(2);

        using var studentClient = Factory.CreateClient();
        studentClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(studentUser));
        var httpRes = await studentClient.GetAsync("/api/v1/conversations/unread-count");
        httpRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = await httpRes.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        doc.RootElement.GetProperty("data").GetProperty("unreadCount").GetInt32().Should().Be(2);

        // Mark conv1 as read ONLY up to m1 -> m2 remains unread, so unread conversation count stays 2!
        var marked = await SendAsync(new MarkConversationAsReadCommand(conv1.Id, m1.Id));
        marked.Should().Be(1);
        (await Db.Messages.AsNoTracking().SingleAsync(m => m.Id == m1.Id)).IsRead.Should().BeTrue();
        (await Db.Messages.AsNoTracking().SingleAsync(m => m.Id == m2.Id)).IsRead.Should().BeFalse();
        (await SendAsync(new GetUnreadConversationCountQuery())).Should().Be(2);

        // Mark all in conv1 -> unread conversation count drops to 1
        var markedRest = await SendAsync(new MarkConversationAsReadCommand(conv1.Id));
        markedRest.Should().Be(1);
        (await SendAsync(new GetUnreadConversationCountQuery())).Should().Be(1);
    }

    [Fact]
    public async Task GetOrCreateConversation_RejectsInactiveTargetUser_AndHandlesConcurrentCreation()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var (inactiveTutorUser, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        inactiveTutorUser.Suspend();
        await Db.SaveChangesAsync();

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var actInactive = () => SendAsync(new GetOrCreateConversationCommand(inactiveTutorUser.Id));
        await actInactive.Should().ThrowAsync<BadRequestException>();

        // Concurrent creation for same pair returns the same conversation ID cleanly
        var results = await Task.WhenAll(
            SendAsync(new GetOrCreateConversationCommand(tutorUser.Id)),
            SendAsync(new GetOrCreateConversationCommand(tutorUser.Id)));
        results[0].Id.Should().Be(results[1].Id);
    }
}
