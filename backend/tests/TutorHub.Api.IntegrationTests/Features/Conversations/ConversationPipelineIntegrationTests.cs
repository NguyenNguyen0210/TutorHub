using System.Data.Common;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text;
using FluentAssertions;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Security;
using TutorHub.Application.Features.Conversations.DTOs;
using TutorHub.Application.Features.Conversations.GetConversationMessages;
using TutorHub.Application.Features.Conversations.GetMyConversations;
using TutorHub.Application.Features.Conversations.GetOrCreateConversation;
using TutorHub.Application.Features.Conversations.GetUnreadConversationCount;
using TutorHub.Application.Features.Conversations.MarkConversationAsRead;
using TutorHub.Application.Features.Conversations.SendMessage;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Persistence;

namespace TutorHub.Api.IntegrationTests;

public class ConversationPipelineIntegrationTests : IntegrationTestBase
{
    public ConversationPipelineIntegrationTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task UnreadConversationCount_MarkAsReadBoundedByLastReadMessageId_AndSendMessageTriggersInboxChanged()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var (tutorUser2, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var conv1 = await SendAsync(new GetOrCreateConversationCommand(tutorUser.Id));
        var conv2 = await SendAsync(new GetOrCreateConversationCommand(tutorUser2.Id));

        // Verify SendMessage pushes ReceiveMessage directly to both participant users (no separate InboxChanged on send)
        var realtimeMock = new Mock<IRealtimeNotifier>();
        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        var sendHandler = new SendMessageCommandHandler(
            Db,
            StubIntegrationClock.Instance,
            Factory.CurrentUser,
            realtimeMock.Object);

        var m1 = await sendHandler.Handle(new SendMessageCommand(conv1.Id, "Msg 1"), CancellationToken.None);
        var m2 = await sendHandler.Handle(new SendMessageCommand(conv1.Id, "Msg 2"), CancellationToken.None);

        realtimeMock.Verify(
            r => r.SendMessageRealtimeAsync(
                It.Is<IEnumerable<Guid>>(ids => ids.Contains(tutorUser.Id) && ids.Contains(studentUser.Id) && ids.Count() == 2),
                It.Is<MessageDto>(m => m.Id == m1.Id),
                It.IsAny<CancellationToken>()),
            Times.Once);
        realtimeMock.Verify(
            r => r.SendMessageRealtimeAsync(
                It.Is<IEnumerable<Guid>>(ids => ids.Contains(tutorUser.Id) && ids.Contains(studentUser.Id) && ids.Count() == 2),
                It.Is<MessageDto>(m => m.Id == m2.Id),
                It.IsAny<CancellationToken>()),
            Times.Once);
        realtimeMock.Verify(
            r => r.SendInboxChangedAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);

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
        var readNotifMock = new Mock<IRealtimeNotifier>();
        var markReadHandler = new MarkConversationAsReadCommandHandler(
            Db,
            StubIntegrationClock.Instance,
            Factory.CurrentUser,
            readNotifMock.Object);
        var marked = await markReadHandler.Handle(new MarkConversationAsReadCommand(conv1.Id, m1.Id), CancellationToken.None);
        marked.Should().Be(1);
        readNotifMock.Verify(n => n.SendInboxChangedAsync(studentUser.Id, conv1.Id, It.IsAny<CancellationToken>()), Times.Once);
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

    [Fact]
    [Trait("Category", "CriticalFlow")]
    public async Task Barriered_SendMessage_IdenticalTimestampAndReversedCommitOrder_PreservesNewestPreviewAndBothMessages()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var conv = await SendAsync(new GetOrCreateConversationCommand(tutorUser.Id));
        Db.ChangeTracker.Clear();

        var connString = Db.Database.GetConnectionString()!;

        // Part 1: Two concurrent messages with the EXACT SAME timestamp; force higher PostgreSQL UUID
        //         to execute INSERT INTO "Messages" and COMMIT FIRST, then lower UUID commits SECOND.
        var frozenTime = new DateTime(2026, 12, 21, 14, 0, 0, DateTimeKind.Utc);
        var gateA = new MessageInsertGateInterceptor(conv.Id, studentUser.Id, tutorUser.Id);
        var gateB = new MessageInsertGateInterceptor(conv.Id, studentUser.Id, tutorUser.Id);

        async Task<MessageDto> SendWithGateAsync(Guid senderId, UserRole role, string text, DateTime timestamp, MessageInsertGateInterceptor gate)
        {
            var opts = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(connString)
                .AddInterceptors(gate)
                .Options;
            var clock = new FixedClock(timestamp);
            await using var ctx = new AppDbContext(opts, clock: clock);
            var actor = new TestCurrentUserService();
            actor.Set(senderId, role);
            var handler = new SendMessageCommandHandler(ctx, clock, actor);
            return await handler.Handle(new SendMessageCommand(conv.Id, text), CancellationToken.None);
        }

        var taskA = Task.Run(() => SendWithGateAsync(studentUser.Id, UserRole.Student, "Same-ts message from student", frozenTime, gateA));
        var taskB = Task.Run(() => SendWithGateAsync(tutorUser.Id, UserRole.Tutor, "Same-ts message from tutor", frozenTime, gateB));

        var idA = await gateA.CapturedMessageId.WaitAsync(TimeSpan.FromSeconds(10));
        var idB = await gateB.CapturedMessageId.WaitAsync(TimeSpan.FromSeconds(10));

        // PostgreSQL compares UUIDs in canonical RFC 4122 hex string order (big-endian bytes).
        var aIsHigher = string.CompareOrdinal(idA.ToString("D"), idB.ToString("D")) > 0;
        MessageDto higherMsg;
        MessageDto lowerMsg;
        if (aIsHigher)
        {
            gateA.Release();
            higherMsg = await taskA.WaitAsync(TimeSpan.FromSeconds(10));
            gateB.Release();
            lowerMsg = await taskB.WaitAsync(TimeSpan.FromSeconds(10));
        }
        else
        {
            gateB.Release();
            higherMsg = await taskB.WaitAsync(TimeSpan.FromSeconds(10));
            gateA.Release();
            lowerMsg = await taskA.WaitAsync(TimeSpan.FromSeconds(10));
        }

        // Verify observable API behavior from GetMyConversations (inbox + direct) and GetOrCreateConversation.
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var msgsPart1 = await Db.Messages.AsNoTracking()
            .Where(m => m.ConversationId == conv.Id)
            .ToListAsync();
        msgsPart1.Should().HaveCount(2);
        msgsPart1.Select(m => m.Id).Should().BeEquivalentTo([higherMsg.Id, lowerMsg.Id]);

        var inboxPart1 = await SendAsync(new GetMyConversationsQuery());
        inboxPart1.Items.Should().ContainSingle();
        inboxPart1.Items[0].LastMessageId.Should().Be(higherMsg.Id);
        inboxPart1.Items[0].LastMessageAt.Should().Be(frozenTime);
        inboxPart1.Items[0].LastMessagePreview.Should().Be(higherMsg.Content);

        var directPart1 = await SendAsync(new GetMyConversationsQuery(ConversationId: conv.Id));
        directPart1.Items.Should().ContainSingle();
        directPart1.Items[0].LastMessageId.Should().Be(higherMsg.Id);
        directPart1.Items[0].LastMessagePreview.Should().Be(higherMsg.Content);

        var getOrCreatePart1 = await SendAsync(new GetOrCreateConversationCommand(tutorUser.Id));
        getOrCreatePart1.LastMessageId.Should().Be(higherMsg.Id);
        getOrCreatePart1.LastMessagePreview.Should().Be(higherMsg.Content);

        // Part 2: Earlier timestamp vs later timestamp with REVERSED commit order (later commits first, earlier commits second).
        var earlierTime = frozenTime.AddSeconds(5);
        var laterTime = frozenTime.AddSeconds(10);
        var gateEarly = new MessageInsertGateInterceptor(conv.Id, studentUser.Id, tutorUser.Id);
        var gateLate = new MessageInsertGateInterceptor(conv.Id, studentUser.Id, tutorUser.Id);

        var earlyTask = Task.Run(() => SendWithGateAsync(studentUser.Id, UserRole.Student, "Earlier message committed late", earlierTime, gateEarly));
        var lateTask = Task.Run(() => SendWithGateAsync(tutorUser.Id, UserRole.Tutor, "Newest message committed first", laterTime, gateLate));

        await Task.WhenAll(gateEarly.CapturedMessageId, gateLate.CapturedMessageId).WaitAsync(TimeSpan.FromSeconds(10));
        gateLate.Release();
        var lateMsg = await lateTask.WaitAsync(TimeSpan.FromSeconds(10));
        gateEarly.Release();
        var earlyMsg = await earlyTask.WaitAsync(TimeSpan.FromSeconds(10));

        var msgsPart2 = await Db.Messages.AsNoTracking()
            .Where(m => m.ConversationId == conv.Id)
            .ToListAsync();
        msgsPart2.Should().HaveCount(4);
        msgsPart2.Select(m => m.Id).Should().Contain([earlyMsg.Id, lateMsg.Id]);

        var inboxPart2 = await SendAsync(new GetMyConversationsQuery());
        inboxPart2.Items.Should().ContainSingle();
        inboxPart2.Items[0].LastMessageId.Should().Be(lateMsg.Id);
        inboxPart2.Items[0].LastMessageAt.Should().Be(laterTime);
        inboxPart2.Items[0].LastMessagePreview.Should().Be("Newest message committed first");

        var getOrCreatePart2 = await SendAsync(new GetOrCreateConversationCommand(tutorUser.Id));
        getOrCreatePart2.LastMessageId.Should().Be(lateMsg.Id);
        getOrCreatePart2.LastMessagePreview.Should().Be("Newest message committed first");
    }

    [Fact]
    public async Task MarkConversationAsRead_WhenCutoffMissingOrBelongsToOtherRoom_UpdatesZeroRows_AndOmittedMarksAll()
    {
        var (tutorUser1, tutor1, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor1, admin.Id);
        var (tutorUser2, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var conv1 = await SendAsync(new GetOrCreateConversationCommand(tutorUser1.Id));
        var conv2 = await SendAsync(new GetOrCreateConversationCommand(tutorUser2.Id));

        SetCurrentUser(tutorUser1.Id, UserRole.Tutor);
        var m1 = await SendAsync(new SendMessageCommand(conv1.Id, "Conv1 msg 1"));
        var m2 = await SendAsync(new SendMessageCommand(conv1.Id, "Conv1 msg 2"));

        SetCurrentUser(tutorUser2.Id, UserRole.Tutor);
        var otherRoomMsg = await SendAsync(new SendMessageCommand(conv2.Id, "Conv2 msg"));

        SetCurrentUser(studentUser.Id, UserRole.Student);

        // Non-existent message ID must NOT fall back to marking all messages read.
        var missingResult = await SendAsync(new MarkConversationAsReadCommand(conv1.Id, Guid.NewGuid()));
        missingResult.Should().Be(0);

        // Message ID from another conversation must NOT mark any message read.
        var wrongRoomResult = await SendAsync(new MarkConversationAsReadCommand(conv1.Id, otherRoomMsg.Id));
        wrongRoomResult.Should().Be(0);

        var stillUnread = await Db.Messages.AsNoTracking()
            .Where(m => m.ConversationId == conv1.Id)
            .ToListAsync();
        stillUnread.Should().OnlyContain(m => !m.IsRead && m.ReadAt == null);
        (await SendAsync(new GetUnreadConversationCountQuery())).Should().Be(2);

        // Explicitly omitting LastReadMessageId keeps the contract of marking all unread incoming messages.
        var allResult = await SendAsync(new MarkConversationAsReadCommand(conv1.Id, null));
        allResult.Should().Be(2);
        var afterAll = await Db.Messages.AsNoTracking()
            .Where(m => m.ConversationId == conv1.Id)
            .ToListAsync();
        afterAll.Should().OnlyContain(m => m.IsRead && m.ReadAt != null);
        afterAll.Select(m => m.Id).Should().BeEquivalentTo([m1.Id, m2.Id]);
    }

    [Fact]
    public async Task MarkConversationAsRead_SameTimestampAndSubMillisecondOrder_MatchesPostgresCursorOrdering()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var conv = await SendAsync(new GetOrCreateConversationCommand(tutorUser.Id));

        var baseTime = new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);
        var sameTsLowId = Guid.Parse("00000000-0000-0000-0000-000000000010");
        var sameTsHighId = Guid.Parse("00000000-0000-0000-0000-000000000020");
        var subMsEarlyHighId = Guid.Parse("ffffffff-ffff-ffff-ffff-fffffffffff1");
        var subMsLateLowId = Guid.Parse("00000000-0000-0000-0000-000000000001");

        Db.Messages.AddRange(
            new Message { Id = sameTsLowId, ConversationId = conv.Id, SenderUserId = tutorUser.Id, Content = "Same ts low", CreatedAt = baseTime },
            new Message { Id = sameTsHighId, ConversationId = conv.Id, SenderUserId = tutorUser.Id, Content = "Same ts high", CreatedAt = baseTime },
            new Message { Id = subMsEarlyHighId, ConversationId = conv.Id, SenderUserId = tutorUser.Id, Content = "Sub-ms early", CreatedAt = baseTime.AddTicks(1_000) }, // +100us
            new Message { Id = subMsLateLowId, ConversationId = conv.Id, SenderUserId = tutorUser.Id, Content = "Sub-ms late", CreatedAt = baseTime.AddTicks(4_000) }    // +400us
        );
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        SetCurrentUser(studentUser.Id, UserRole.Student);

        // Verify PostgreSQL cursor ordering matches (CreatedAt, Id) DESC: late -> early -> sameHigh -> sameLow
        var page1 = await SendAsync(new GetConversationMessagesQuery(conv.Id, null, 2));
        page1.Items.Select(m => m.Id).Should().ContainInOrder(subMsLateLowId, subMsEarlyHighId);
        var page2 = await SendAsync(new GetConversationMessagesQuery(conv.Id, page1.NextCursor, 2));
        page2.Items.Select(m => m.Id).Should().ContainInOrder(sameTsHighId, sameTsLowId);

        // Cutoff = sameTsHighId must mark BOTH sameTsLowId and sameTsHighId, leaving sub-ms newer messages unread.
        var markedSameTs = await SendAsync(new MarkConversationAsReadCommand(conv.Id, sameTsHighId));
        markedSameTs.Should().Be(2);

        var statesAfterFirst = await Db.Messages.AsNoTracking()
            .Where(m => m.ConversationId == conv.Id)
            .ToDictionaryAsync(m => m.Id, m => m.IsRead);
        statesAfterFirst[sameTsLowId].Should().BeTrue();
        statesAfterFirst[sameTsHighId].Should().BeTrue();
        statesAfterFirst[subMsEarlyHighId].Should().BeFalse();
        statesAfterFirst[subMsLateLowId].Should().BeFalse();

        // Cutoff = subMsEarlyHighId (+100us) must mark ONLY subMsEarlyHighId, leaving subMsLateLowId (+400us) unread.
        var markedSubMs = await SendAsync(new MarkConversationAsReadCommand(conv.Id, subMsEarlyHighId));
        markedSubMs.Should().Be(1);

        var statesAfterSecond = await Db.Messages.AsNoTracking()
            .Where(m => m.ConversationId == conv.Id)
            .ToDictionaryAsync(m => m.Id, m => m.IsRead);
        statesAfterSecond[subMsEarlyHighId].Should().BeTrue();
        statesAfterSecond[subMsLateLowId].Should().BeFalse();
    }

    [Fact]
    public async Task SendMessage_AndReadQueries_ExecuteNoPostCommitQueries_AndUseNarrowProjections()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var conv = await SendAsync(new GetOrCreateConversationCommand(tutorUser.Id));
        Db.ChangeTracker.Clear();

        var connString = Db.Database.GetConnectionString()!;
        var sqlRecorder = new SqlRecordingInterceptor();
        var opts = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connString)
            .AddInterceptors(sqlRecorder, new TransactionCommitObserverInterceptor(sqlRecorder))
            .Options;

        await using var ctx = new AppDbContext(opts, clock: StubIntegrationClock.Instance);
        var actor = new TestCurrentUserService();
        actor.Set(studentUser.Id, UserRole.Student);

        // 1. SendMessage persists Message via one SaveChangesAsync and pushes SignalR strictly after DB commit.
        var messageWasCommittedBeforePush = false;
        var realtimeMock = new Mock<IRealtimeNotifier>();
        realtimeMock
            .Setup(r => r.SendMessageRealtimeAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<MessageDto>(), It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<Guid>, MessageDto, CancellationToken>(async (_, dto, ct) =>
            {
                var verifyOpts = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).Options;
                await using var verifyCtx = new AppDbContext(verifyOpts);
                messageWasCommittedBeforePush = await verifyCtx.Messages.AsNoTracking().AnyAsync(m => m.Id == dto.Id, ct);
            });

        var sendHandler = new SendMessageCommandHandler(ctx, StubIntegrationClock.Instance, actor, realtimeMock.Object);
        var sent = await sendHandler.Handle(new SendMessageCommand(conv.Id, "Hello before commit"), CancellationToken.None);
        sent.SenderName.Should().Be(studentUser.FullName);
        messageWasCommittedBeforePush.Should().BeTrue("SignalR must only be pushed after the message is committed in PostgreSQL");
        sqlRecorder.Commands.Should().HaveCount(2, "SendMessage should run 1 participant/sender projection and 1 INSERT INTO Messages");
        sqlRecorder.Commands.Should().NotContain(sql => sql.Contains("UPDATE \"Conversations\"", StringComparison.Ordinal));
        sqlRecorder.CommandsAfterCommit.Should().BeEmpty("SendMessage must fetch sender info before saving");

        // 1b. If SaveChangesAsync fails, SignalR must NOT be called.
        var failingRealtimeMock = new Mock<IRealtimeNotifier>();
        var failingOpts = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connString)
            .AddInterceptors(new FailingSaveChangesInterceptor())
            .Options;
        await using var failingCtx = new AppDbContext(failingOpts, clock: StubIntegrationClock.Instance);
        var failingHandler = new SendMessageCommandHandler(failingCtx, StubIntegrationClock.Instance, actor, failingRealtimeMock.Object);
        await FluentActions.Awaiting(() => failingHandler.Handle(new SendMessageCommand(conv.Id, "Must rollback"), CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>();
        failingRealtimeMock.Verify(
            r => r.SendMessageRealtimeAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<MessageDto>(), It.IsAny<CancellationToken>()),
            Times.Never);
        failingRealtimeMock.Verify(
            r => r.SendInboxChangedAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);

        // 2. GetMyConversations direct lookup and list derive latest message with scalar index seeks + PK batch (no global ROW_NUMBER scan or N+1).
        sqlRecorder.Reset();
        var myConvsHandler = new GetMyConversationsQueryHandler(ctx, actor);
        var direct = await myConvsHandler.Handle(new GetMyConversationsQuery(ConversationId: conv.Id), CancellationToken.None);
        direct.Items.Should().ContainSingle();
        direct.Items[0].LastMessageId.Should().Be(sent.Id);
        direct.Items[0].LastMessagePreview.Should().Be("Hello before commit");
        sqlRecorder.Commands.Should().HaveCount(2, "Direct conversation lookup should run 1 conversation PK lookup + 1 latest-message index seek");
        sqlRecorder.Commands.Should().NotContain(sql => sql.Contains("ROW_NUMBER()", StringComparison.OrdinalIgnoreCase));
        sqlRecorder.Commands.Should().NotContain(sql => sql.Contains("PasswordHash", StringComparison.Ordinal));
        sqlRecorder.Commands.Should().NotContain(sql => sql.Contains("\"Bio\"", StringComparison.Ordinal));

        sqlRecorder.Reset();
        var inbox = await myConvsHandler.Handle(new GetMyConversationsQuery(PageSize: 20), CancellationToken.None);
        inbox.Items.Should().ContainSingle();
        inbox.Items[0].LastMessageId.Should().Be(sent.Id);
        inbox.Items[0].LastMessagePreview.Should().Be("Hello before commit");
        sqlRecorder.Commands.Should().HaveCount(4, "Non-empty inbox should run profile lookup, paginated conversation query, PK preview batch, and unread-count batch");
        sqlRecorder.Commands.Should().NotContain(sql => sql.Contains("ROW_NUMBER()", StringComparison.OrdinalIgnoreCase));
        sqlRecorder.Commands.Should().NotContain(sql => sql.Contains("PasswordHash", StringComparison.Ordinal));
        sqlRecorder.Commands.Should().NotContain(sql => sql.Contains("\"Bio\"", StringComparison.Ordinal));

        // 2b. Empty inbox skips both the PK preview batch and the unread-count GROUP BY query on Messages.
        var (lonelyTutor, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        sqlRecorder.Reset();
        actor.Set(lonelyTutor.Id, UserRole.Tutor);
        var emptyInbox = await myConvsHandler.Handle(new GetMyConversationsQuery(PageSize: 20), CancellationToken.None);
        emptyInbox.Items.Should().BeEmpty();
        sqlRecorder.Commands.Should().HaveCount(2, "Empty inbox should skip preview batch and unread-count GROUP BY queries");
        sqlRecorder.Commands.Should().NotContain(sql => sql.Contains("GROUP BY", StringComparison.OrdinalIgnoreCase));
        sqlRecorder.Commands.Should().NotContain(sql => sql.Contains("ROW_NUMBER()", StringComparison.OrdinalIgnoreCase));
        actor.Set(studentUser.Id, UserRole.Student);

        // 3. GetConversationMessages must use narrow projections without loading User.PasswordHash.
        sqlRecorder.Reset();
        var messagesHandler = new GetConversationMessagesQueryHandler(ctx, actor);
        var msgs = await messagesHandler.Handle(new GetConversationMessagesQuery(conv.Id, null, 20), CancellationToken.None);
        msgs.Items.Should().ContainSingle().Which.SenderName.Should().Be(studentUser.FullName);
        sqlRecorder.Commands.Should().NotContain(sql => sql.Contains("PasswordHash", StringComparison.Ordinal));

        // 4. Outsider is rejected on GetConversationMessages, MarkConversationAsRead, and SendMessage.
        actor.Set(lonelyTutor.Id, UserRole.Tutor);
        await FluentActions.Awaiting(() => messagesHandler.Handle(new GetConversationMessagesQuery(conv.Id, null, 20), CancellationToken.None))
            .Should().ThrowAsync<ForbiddenException>();
        await FluentActions.Awaiting(() => sendHandler.Handle(new SendMessageCommand(conv.Id, "Denied"), CancellationToken.None))
            .Should().ThrowAsync<ForbiddenException>();
        var markReadHandler = new MarkConversationAsReadCommandHandler(ctx, StubIntegrationClock.Instance, actor);
        await FluentActions.Awaiting(() => markReadHandler.Handle(new MarkConversationAsReadCommand(conv.Id, sent.Id), CancellationToken.None))
            .Should().ThrowAsync<ForbiddenException>();
    }

    [Fact]
    public async Task MarkConversationAsRead_Over50UnreadMessages_MarksOnlyViewedWindow_UntilOlderPageLoaded()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var (otherTutorUser, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var conv = await SendAsync(new GetOrCreateConversationCommand(tutorUser.Id));
        var otherConv = await SendAsync(new GetOrCreateConversationCommand(otherTutorUser.Id));

        SetCurrentUser(otherTutorUser.Id, UserRole.Tutor);
        var otherConvMsg = await SendAsync(new SendMessageCommand(otherConv.Id, "Other room msg"));

        var baseTime = new DateTime(2026, 12, 22, 8, 0, 0, DateTimeKind.Utc);
        var seeded = Enumerable.Range(1, 60)
            .Select(i => new Message
            {
                Id = Guid.NewGuid(),
                ConversationId = conv.Id,
                SenderUserId = tutorUser.Id,
                Content = $"Unread message #{i}",
                CreatedAt = baseTime.AddSeconds(i)
            })
            .ToList();
        Db.Messages.AddRange(seeded);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        SetCurrentUser(studentUser.Id, UserRole.Student);

        // Page 1 returns the 50 newest messages (#60 down to #11) with HasMore = true.
        var page1 = await SendAsync(new GetConversationMessagesQuery(conv.Id, null, 50));
        page1.Items.Should().HaveCount(50);
        page1.HasMore.Should().BeTrue();
        page1.Items[0].Content.Should().Be("Unread message #60");
        page1.Items[^1].Content.Should().Be("Unread message #11");

        // Invalid FirstReadMessageId (missing or from another conversation) must update zero rows.
        (await SendAsync(new MarkConversationAsReadCommand(conv.Id, page1.Items[0].Id, Guid.NewGuid()))).Should().Be(0);
        (await SendAsync(new MarkConversationAsReadCommand(conv.Id, page1.Items[0].Id, otherConvMsg.Id))).Should().Be(0);

        // Marking only the viewed 50-message window [#11 .. #60] leaves unseen older messages #1..#10 unread!
        var markedPage1 = await SendAsync(new MarkConversationAsReadCommand(conv.Id, page1.Items[0].Id, page1.Items[^1].Id));
        markedPage1.Should().Be(50);

        var inboxAfterPage1 = await SendAsync(new GetMyConversationsQuery(ConversationId: conv.Id));
        inboxAfterPage1.Items.Should().ContainSingle();
        inboxAfterPage1.Items[0].UnreadCount.Should().Be(10);
        inboxAfterPage1.Items[0].LastMessageId.Should().Be(seeded[^1].Id);
        inboxAfterPage1.Items[0].LastMessagePreview.Should().Be("Unread message #60");

        var remainingUnreadIds = await Db.Messages.AsNoTracking()
            .Where(m => m.ConversationId == conv.Id && !m.IsRead)
            .OrderBy(m => m.CreatedAt)
            .Select(m => m.Content)
            .ToListAsync();
        remainingUnreadIds.Should().HaveCount(10);
        remainingUnreadIds[0].Should().Be("Unread message #1");
        remainingUnreadIds[^1].Should().Be("Unread message #10");

        // Loading page 2 via cursor shows older unread messages #10 down to #1; marking up to #60 clears the rest.
        var page2 = await SendAsync(new GetConversationMessagesQuery(conv.Id, page1.NextCursor, 50));
        page2.Items.Should().HaveCount(10);
        page2.HasMore.Should().BeFalse();
        page2.Items.Should().OnlyContain(m => !m.IsRead);

        var markedPage2 = await SendAsync(new MarkConversationAsReadCommand(conv.Id, page1.Items[0].Id, null));
        markedPage2.Should().Be(10);

        var inboxAfterPage2 = await SendAsync(new GetMyConversationsQuery(ConversationId: conv.Id));
        inboxAfterPage2.Items[0].UnreadCount.Should().Be(0);
    }

    [Fact]
    public async Task GetMyConversations_OrdersByLatestMessageDescending_AndPaginatesWithoutNPlusOne()
    {
        var (tutor1, profile1, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (student, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, profile1, admin.Id);
        var (tutor2, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (tutor3, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (emptyTutor, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);

        SetCurrentUser(student.Id, UserRole.Student);
        var conv1 = await SendAsync(new GetOrCreateConversationCommand(tutor1.Id));
        var conv2 = await SendAsync(new GetOrCreateConversationCommand(tutor2.Id));
        var conv3 = await SendAsync(new GetOrCreateConversationCommand(tutor3.Id));
        _ = await SendAsync(new GetOrCreateConversationCommand(emptyTutor.Id)); // Empty: must stay out of inbox

        var t0 = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
        Db.Messages.AddRange(
            new Message { Id = Guid.NewGuid(), ConversationId = conv1.Id, SenderUserId = tutor1.Id, Content = "Oldest conv", CreatedAt = t0.AddMinutes(1) },
            new Message { Id = Guid.NewGuid(), ConversationId = conv2.Id, SenderUserId = tutor2.Id, Content = "Middle conv", CreatedAt = t0.AddMinutes(2) },
            new Message { Id = Guid.NewGuid(), ConversationId = conv3.Id, SenderUserId = tutor3.Id, Content = "Newest conv", CreatedAt = t0.AddMinutes(3) }
        );
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var connString = Db.Database.GetConnectionString()!;
        var sqlRecorder = new SqlRecordingInterceptor();
        var opts = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connString).AddInterceptors(sqlRecorder).Options;
        await using var ctx = new AppDbContext(opts, clock: StubIntegrationClock.Instance);
        var actor = new TestCurrentUserService();
        actor.Set(student.Id, UserRole.Student);
        var handler = new GetMyConversationsQueryHandler(ctx, actor);

        var p1 = await handler.Handle(new GetMyConversationsQuery(null, 2), CancellationToken.None);
        p1.Items.Select(c => c.Id).Should().ContainInOrder(conv3.Id, conv2.Id);
        p1.HasMore.Should().BeTrue();
        sqlRecorder.Commands.Should().HaveCount(4, "3 conversations must use fixed 4 queries (no N+1) and no global ROW_NUMBER scan");
        sqlRecorder.Commands.Should().NotContain(sql => sql.Contains("ROW_NUMBER()", StringComparison.OrdinalIgnoreCase));

        var p2 = await handler.Handle(new GetMyConversationsQuery(p1.NextCursor, 2), CancellationToken.None);
        p2.Items.Select(c => c.Id).Should().ContainSingle().Which.Should().Be(conv1.Id);
        p2.HasMore.Should().BeFalse();

        // Malformed cursors safely return first page; null-timestamp tail cursor returns empty page.
        var badCursorPage = await handler.Handle(new GetMyConversationsQuery("!bad-base64!", 2), CancellationToken.None);
        badCursorPage.Items.Select(c => c.Id).Should().ContainInOrder(conv3.Id, conv2.Id);
        var nullTailCursor = Convert.ToBase64String("null_00000000-0000-0000-0000-000000000001"u8);
        (await handler.Handle(new GetMyConversationsQuery(nullTailCursor, 2), CancellationToken.None)).Items.Should().BeEmpty();
    }

    [Fact]
    public async Task SendMessageHttp_RequiresIdempotencyKey_ReplaysIdenticalRetry_AndRejectsMismatch()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        SetCurrentUser(studentUser.Id, UserRole.Student);
        var conv = await SendAsync(new GetOrCreateConversationCommand(tutorUser.Id));

        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        using var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(studentUser));

        var endpoint = $"/api/v1/conversations/{conv.Id}/messages";

        // 1. Missing Idempotency-Key header is rejected with 400 Bad Request.
        var missingKeyResp = await client.PostAsJsonAsync(endpoint, new { content = "No key" });
        missingKeyResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 2. First request with Idempotency-Key creates 1 message.
        var key = $"msg-{Guid.NewGuid()}";
        using var req1 = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(new { content = "Idempotent hello" })
        };
        req1.Headers.Add("Idempotency-Key", key);
        var resp1 = await client.SendAsync(req1);
        resp1.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc1 = JsonDocument.Parse(await resp1.Content.ReadAsStringAsync());
        var firstMessageId = doc1.RootElement.GetProperty("data").GetProperty("id").GetGuid();

        // 3. Exact retry with same Idempotency-Key replays cached 200 response without inserting a second message.
        using var req2 = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(new { content = "Idempotent hello" })
        };
        req2.Headers.Add("Idempotency-Key", key);
        var resp2 = await client.SendAsync(req2);
        resp2.StatusCode.Should().Be(HttpStatusCode.OK);
        resp2.Headers.TryGetValues("Idempotency-Replay", out var replayHeader).Should().BeTrue();
        replayHeader.Should().Contain("true");
        using var doc2 = JsonDocument.Parse(await resp2.Content.ReadAsStringAsync());
        doc2.RootElement.GetProperty("data").GetProperty("id").GetGuid().Should().Be(firstMessageId);

        (await Db.Messages.AsNoTracking().CountAsync(m => m.ConversationId == conv.Id)).Should().Be(1);

        // 4. Reusing same Idempotency-Key with a different payload returns 422 Unprocessable Entity.
        using var req3 = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(new { content = "Different text" })
        };
        req3.Headers.Add("Idempotency-Key", key);
        var resp3 = await client.SendAsync(req3);
        resp3.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // 5. EF Core model snapshot has no pending model changes and legacy attachment schema is dropped.
        Db.Database.HasPendingModelChanges().Should().BeFalse();
        var attachmentTable = await Db.Database
            .SqlQueryRaw<string>(@"SELECT COALESCE(to_regclass('public.""ConversationAttachments""')::text, '') AS ""Value""")
            .SingleAsync();
        attachmentTable.Should().BeEmpty();
        var attachmentColumns = await Db.Database
            .SqlQueryRaw<string>(@"SELECT column_name AS ""Value"" FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'Messages' AND column_name LIKE 'Attachment%'")
            .ToListAsync();
        attachmentColumns.Should().BeEmpty();
    }

    [Fact]
    public async Task GetMyConversations_SupportsVietnameseSearch_UnreadOnlyFilter_AndUsesUnreadPartialIndex()
    {
        var (tutor1, profile1, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (student, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, profile1, admin.Id);
        var (tutor2, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (tutor3, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);

        student.FullName = "Nguyễn Văn Học Viên";
        tutor1.FullName = "Nguyễn Minh Anh";
        tutor2.FullName = "Đỗ Quốc Bảo";
        tutor3.FullName = "Trần Thu Hà";
        await Db.SaveChangesAsync();

        SetCurrentUser(student.Id, UserRole.Student);
        var conv1 = await SendAsync(new GetOrCreateConversationCommand(tutor1.Id));
        var conv2 = await SendAsync(new GetOrCreateConversationCommand(tutor2.Id));
        var conv3 = await SendAsync(new GetOrCreateConversationCommand(tutor3.Id));

        var t0 = new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);
        var msg2 = new Message { Id = Guid.NewGuid(), ConversationId = conv2.Id, SenderUserId = tutor2.Id, Content = "Read 2", CreatedAt = t0.AddMinutes(2) };
        msg2.MarkAsRead(t0.AddMinutes(3));
        Db.Messages.AddRange(
            new Message { Id = Guid.NewGuid(), ConversationId = conv1.Id, SenderUserId = tutor1.Id, Content = "Unread 1", CreatedAt = t0.AddMinutes(1) },
            msg2,
            new Message { Id = Guid.NewGuid(), ConversationId = conv3.Id, SenderUserId = tutor3.Id, Content = "Unread 3", CreatedAt = t0.AddMinutes(4) }
        );
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        SetCurrentUser(student.Id, UserRole.Student);

        // 1. Vietnamese accent-insensitive search matches counterparty name (including Đ -> d).
        var searchMinhAnh = await SendAsync(new GetMyConversationsQuery(PageSize: 20, Search: "minh anh"));
        searchMinhAnh.Items.Should().ContainSingle().Which.Id.Should().Be(conv1.Id);

        var searchDoQuoc = await SendAsync(new GetMyConversationsQuery(PageSize: 20, Search: "do quoc"));
        searchDoQuoc.Items.Should().ContainSingle().Which.Id.Should().Be(conv2.Id);

        // Searching own name must NOT match unrelated counterparties.
        var searchSelf = await SendAsync(new GetMyConversationsQuery(PageSize: 20, Search: "hoc vien"));
        searchSelf.Items.Should().BeEmpty();

        // 2. UnreadOnly filter returns only conversations with unread incoming messages.
        var unreadOnly = await SendAsync(new GetMyConversationsQuery(PageSize: 20, UnreadOnly: true));
        unreadOnly.Items.Select(c => c.Id).Should().ContainInOrder(conv3.Id, conv1.Id);

        // Combined Search + UnreadOnly.
        var combined = await SendAsync(new GetMyConversationsQuery(PageSize: 20, Search: "nguyen", UnreadOnly: true));
        combined.Items.Should().ContainSingle().Which.Id.Should().Be(conv1.Id);

        // Overlong search keyword is rejected with 400.
        await FluentActions.Awaiting(() => SendAsync(new GetMyConversationsQuery(PageSize: 20, Search: new string('x', 161))))
            .Should().ThrowAsync<BadRequestException>();

        // 3. Optimized GetUnreadConversationCountQuery returns exact count (2).
        var totalUnread = await SendAsync(new GetUnreadConversationCountQuery());
        totalUnread.Should().Be(2);

        // 4. Verify partial index IX_Messages_Unread exists in PostgreSQL and snapshot has no pending changes.
        var indexDef = await Db.Database
            .SqlQueryRaw<string>(@"SELECT indexdef AS ""Value"" FROM pg_indexes WHERE tablename = 'Messages' AND indexname = 'IX_Messages_Unread'")
            .FirstOrDefaultAsync();
        indexDef.Should().NotBeNullOrWhiteSpace();
        indexDef!.Should().Contain("IsRead");
        Db.Database.HasPendingModelChanges().Should().BeFalse();
    }

    private sealed class FixedClock(DateTime utcNow) : IClock
    {
        public DateTime UtcNow { get; } = utcNow;
    }

    private sealed class MessageInsertGateInterceptor(params Guid[] excludedIds) : DbCommandInterceptor
    {
        private readonly HashSet<Guid> _excluded = [.. excludedIds];
        private readonly TaskCompletionSource<Guid> _capturedId = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<Guid> CapturedMessageId => _capturedId.Task;
        public void Release() => _release.TrySetResult();

        private async Task GateIfInsertAsync(DbCommand command, CancellationToken cancellationToken)
        {
            if (command.CommandText.Contains("INSERT INTO \"Messages\"", StringComparison.Ordinal))
            {
                var messageId = command.Parameters.Cast<DbParameter>()
                    .Select(p => p.Value)
                    .OfType<Guid>()
                    .First(id => !_excluded.Contains(id));
                _capturedId.TrySetResult(messageId);
                await _release.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            await GateIfInsertAsync(command, cancellationToken);
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            await GateIfInsertAsync(command, cancellationToken);
            return result;
        }
    }

    private sealed class SqlRecordingInterceptor : DbCommandInterceptor
    {
        private bool _committed;
        public List<string> Commands { get; } = [];
        public List<string> CommandsAfterCommit { get; } = [];

        public void Reset()
        {
            _committed = false;
            Commands.Clear();
            CommandsAfterCommit.Clear();
        }

        private void Record(string sql)
        {
            Commands.Add(sql);
            if (_committed) CommandsAfterCommit.Add(sql);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Record(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Record(command.CommandText);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            Record(command.CommandText);
            return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
        }

        public void MarkCommitted() => _committed = true;
    }

    private sealed class TransactionCommitObserverInterceptor(SqlRecordingInterceptor recorder) : DbTransactionInterceptor
    {
        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            recorder.MarkCommitted();
            return base.TransactionCommittedAsync(transaction, eventData, cancellationToken);
        }

        public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData)
        {
            recorder.MarkCommitted();
            base.TransactionCommitted(transaction, eventData);
        }
    }

    private sealed class FailingSaveChangesInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Simulated database commit failure.");
    }
}

public class ConversationInboxTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Theory]
    [InlineData(UserRole.Student)]
    [InlineData(UserRole.Tutor)]
    public async Task EmptyConversation_OpensWithoutAppearingInEitherInbox_UntilFirstMessage(UserRole initiator)
    {
        var (tutor, profile, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (student, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, profile, admin.Id);
        var sender = initiator == UserRole.Student ? student : tutor;
        var recipient = initiator == UserRole.Student ? tutor : student;
        SetCurrentUser(sender.Id, initiator);
        var conversation = await SendAsync(new GetOrCreateConversationCommand(recipient.Id));

        foreach (var participant in new[] { student, tutor })
        {
            SetCurrentUser(participant.Id, participant.Role);
            var inbox = await SendAsync(new GetMyConversationsQuery(PageSize: 1));
            inbox.Items.Should().BeEmpty();
            inbox.HasMore.Should().BeFalse();
            inbox.NextCursor.Should().BeNull();

            using var client = Factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
                Scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(participant));
            var response = await client.GetAsync($"/api/v1/conversations/{conversation.Id}");
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            json.RootElement.GetProperty("data").GetProperty("id").GetGuid().Should().Be(conversation.Id);
        }

        SetCurrentUser(sender.Id, initiator);
        (await SendAsync(new GetOrCreateConversationCommand(recipient.Id))).Id.Should().Be(conversation.Id);
        var message = await SendAsync(new SendMessageCommand(conversation.Id, "Hello, let's arrange our lesson."));
        foreach (var participant in new[] { student, tutor })
        {
            SetCurrentUser(participant.Id, participant.Role);
            var inbox = await SendAsync(new GetMyConversationsQuery());
            inbox.Items.Should().ContainSingle().Which.LastMessageId.Should().Be(message.Id);
            inbox.Items[0].UnreadCount.Should().Be(participant.Id == sender.Id ? 0 : 1);
        }
        (await Db.Messages.AsNoTracking().CountAsync(m => m.ConversationId == conversation.Id)).Should().Be(1);
    }

    [Fact]
    public async Task EmptyConversation_CannotBeOpenedByAnUnrelatedUser()
    {
        var (tutor, profile, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (student, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, profile, admin.Id);
        SetCurrentUser(student.Id, UserRole.Student);
        var conversation = await SendAsync(new GetOrCreateConversationCommand(tutor.Id));
        var (outsider, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        SetCurrentUser(outsider.Id, UserRole.Tutor);
        using var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            Scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(outsider));
        (await client.GetAsync($"/api/v1/conversations/{conversation.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"/api/v1/conversations/{Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(new GetMyConversationsQuery())).Items.Should().BeEmpty();

        // Self-conversation and same-role (tutor-tutor) pairs are rejected.
        await FluentActions.Awaiting(() => SendAsync(new GetOrCreateConversationCommand(outsider.Id)))
            .Should().ThrowAsync<BadRequestException>();
        await FluentActions.Awaiting(() => SendAsync(new GetOrCreateConversationCommand(tutor.Id)))
            .Should().ThrowAsync<BadRequestException>();
    }
}
