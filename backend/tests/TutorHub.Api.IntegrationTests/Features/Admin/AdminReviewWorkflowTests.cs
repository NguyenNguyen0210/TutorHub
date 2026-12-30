using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Security;
using TutorHub.Application.Features.Administration.AuditLogs.GetAdminAuditLogs;
using TutorHub.Application.Features.Administration.Dashboard.GetAdminDashboardStats;
using TutorHub.Application.Features.Services.PublishService;
using TutorHub.Application.Features.StudentWallets.AdminGetTopUpRequests;
using TutorHub.Application.Features.Transactions.GetAdminTransactions;
using TutorHub.Application.Features.TutorApplications.ApproveTutorApplication;
using TutorHub.Application.Features.TutorApplications.RejectTutorApplication;
using TutorHub.Application.Features.Users.GetAdminUserById;
using TutorHub.Application.Features.Users.GetAdminUsers;
using TutorHub.Application.Features.Users.SuspendUser;
using TutorHub.Application.Features.Wallets.GetAdminWithdrawals;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

public class AdminActionQueueTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task QueueCountsMatchActionableLists_ExcludeGatewayTopups_AndIgnoreFinancialDatePeriod()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (user, profile, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var wallet = new Wallet { Id = Guid.NewGuid(), UserId = user.Id, StudentProfileId = profile.Id, CreatedAt = DateTime.UtcNow };
        Db.Wallets.Add(wallet);
        var old = DateTime.UtcNow.AddDays(-60);
        TopUpRequest Topup(string reference, string? note = null) => new() { Id = Guid.NewGuid(), WalletId = wallet.Id, Amount = 100000, TransferReference = reference + Guid.NewGuid().ToString("N"), AdminNote = note, RequestedAt = old };
        var manual = Topup("BANK-");
        var manualWithVnPayNote = Topup("BANK-", "Paid through VNPay gateway");
        var gateway = Topup("topup-");
        Db.TopUpRequests.AddRange(manual, gateway, manualWithVnPayNote);
        Db.Withdrawals.Add(new Withdrawal { Id = Guid.NewGuid(), WalletId = wallet.Id, Amount = 50000, BankName = "Bank", AccountNumber = "123456789", AccountHolderName = "STUDENT", RequestedAt = old });
        var booking = new Booking { Id = Guid.NewGuid(), StudentProfileId = profile.Id, TutorProfileId = tutor.Id, ServiceId = service.Id, SubjectId = service.SubjectId, TotalPrice = service.Price, TotalSessions = 3, SessionDurationMinutes = 60, CreatedAt = old };
        booking.Cancel(CancelledBy.Student, "Test setup", old);
        Db.Bookings.Add(booking);
        var refund = Transaction.CreateRefund(booking.Id, null, null, null, 100000m, $"REF-{Guid.NewGuid():N}", "Outstanding external refund", old);
        refund.SettlementRequired = true; Db.Transactions.Add(refund); await Db.SaveChangesAsync();
        SetCurrentUser(admin.Id, UserRole.Admin);
        var all = await SendAsync(new GetAdminDashboardStatsQuery());
        var today = await SendAsync(new GetAdminDashboardStatsQuery(DashboardPeriod.Today));
        today.ActionQueue.Should().Be(all.ActionQueue);
        var topups = await SendAsync(new AdminGetTopUpRequestsQuery(ReviewableOnly: true, PageSize: 100));
        all.ActionQueue.ReviewableTopUpsCount.Should().Be(topups.TotalCount);
        topups.Items.Where(t => t.StudentWalletId == wallet.Id)
            .Select(t => t.Id)
            .Should()
            .BeEquivalentTo([manual.Id, manualWithVnPayNote.Id]);
        topups.Items.Should().NotContain(t => t.Id == gateway.Id);
        var withdrawals = await SendAsync(new GetAdminWithdrawalsQuery(Status: WithdrawalStatus.Pending, Role: UserRole.Student));
        all.ActionQueue.PendingStudentWithdrawalsCount.Should().Be(withdrawals.TotalCount);
        var refunds = await SendAsync(new GetAdminTransactionsQuery(Type: TransactionType.StudentRefund, SettlementRequired: true));
        all.ActionQueue.OutstandingRefundsCount.Should().Be(refunds.TotalCount);
        (await Db.Wallets.AsNoTracking().SingleAsync(w => w.Id == wallet.Id)).AvailableBalance.Should().Be(0);
    }
}

public class AdminAuditLogReviewTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task Filters_SearchesBeforePaging_UsesVietnamDayBoundaries_AndPreservesOriginalDetail()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (student, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        admin.FullName = "Nguyễn Hải Yến";
        var marker = Guid.NewGuid().ToString();
        var start = new DateTime(2026, 11, 3, 17, 0, 0, DateTimeKind.Utc);
        var records = new[] { -1, 0, 3600, 86399, 86400 }.Select(seconds => new AuditLog
        {
            Id = Guid.NewGuid(), UserId = admin.Id, Action = "ADMIN_CONVERSATION_INSPECTED", EntityName = "Conversation",
            EntityId = marker, CorrelationId = "corr-%_" + marker, CreatedAt = start.AddSeconds(seconds),
            NewValuesJson = " {\"returnedCount\":0,\"operationalReason\":\"  original reason  \"} "
        }).ToArray();
        Db.AuditLogs.AddRange(records);
        await Db.SaveChangesAsync();
        SetCurrentUser(admin.Id, UserRole.Admin);
        var filter = new AdminGetAuditLogsQuery(EntityId: marker, Search: "nguyen hai yen", DateFrom: new DateTime(2026, 11, 4), DateTo: new DateTime(2026, 11, 4), PageSize: 2, OldestFirst: true);
        var first = await SendAsync(filter);
        first.TotalCount.Should().Be(3);
        first.TotalPages.Should().Be(2);
        first.HasNextPage.Should().BeTrue();
        first.Items.Select(x => x.Id).Should().Equal(records[1].Id, records[2].Id);
        var next = await SendAsync(filter with { PageNumber = 2 });
        next.Items.Should().ContainSingle(x => x.Id == records[3].Id);
        next.HasNextPage.Should().BeFalse();
        next.HasPreviousPage.Should().BeTrue();
        var descending = await SendAsync(filter with { OldestFirst = false });
        descending.Items.First().Id.Should().Be(records[3].Id);
        (await SendAsync(filter with { Search = "%_", Action = "ADMIN_CONVERSATION_INSPECTED" })).TotalCount.Should().Be(3);
        (await SendAsync(filter with { Search = marker })).TotalCount.Should().Be(3);
        (await SendAsync(filter with { Search = "", Action = "NotAnEvent" })).TotalCount.Should().Be(0);
        var invalid = () => SendAsync(filter with { DateFrom = new DateTime(2026, 11, 5) });
        await invalid.Should().ThrowAsync<BadRequestException>();
        var options = await SendAsync(new AdminGetAuditOptionsQuery());
        options.Entities.Should().Contain("Conversation");
        options.Actions.Should().Contain("ADMIN_CONVERSATION_INSPECTED");

        using var client = Factory.CreateClient();
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(admin));
        var detail = await client.GetAsync($"/api/v1/admin/audit-logs/{records[1].Id}");
        detail.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("data").GetProperty("newValuesJson").GetString().Should().Be(records[1].NewValuesJson);
        (await client.GetAsync($"/api/v1/admin/audit-logs/{Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        SetCurrentUser(student.Id, UserRole.Student);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(student));
        foreach (var suffix in new[] { "", "/options", $"/{records[1].Id}" })
            (await client.GetAsync("/api/v1/admin/audit-logs" + suffix)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}

public class AdminCatalogWorkflowTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task SubjectReferencedByPackage_CannotBeDeletedEvenWithoutTutorSubjectLink()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (_, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        Db.TutorSubjects.RemoveRange(await Db.TutorSubjects.Where(t => t.SubjectId == service.SubjectId).ToListAsync());
        await Db.SaveChangesAsync();
        SetCurrentUser(admin.Id, UserRole.Admin);
        using var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Scope.ServiceProvider.GetRequiredService<IJwtService>().GenerateAccessToken(admin));
        (await client.DeleteAsync($"/api/v1/admin/subjects/{service.SubjectId}")).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Db.Subjects.AnyAsync(s => s.Id == service.SubjectId)).Should().BeTrue();
        (await Db.Services.AnyAsync(s => s.Id == service.Id)).Should().BeTrue();
    }

    [Fact]
    public async Task AdminCreatesUpdatesDeletesAndRestoresCatalog_WithRelationshipGuards()
    {
        var (_, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        SetCurrentUser(admin.Id, UserRole.Admin);
        using var client = Factory.CreateClient();
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(admin));
        var name = $"Category {Guid.NewGuid():N}";
        var created = await client.PostAsJsonAsync("/api/v1/admin/categories", new { name, description = "Category description" });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var categoryId = await ReadId(created);
        (await client.PostAsJsonAsync("/api/v1/admin/categories", new { name })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        var subject = await client.PostAsJsonAsync("/api/v1/admin/subjects", new { name = $"Subject {Guid.NewGuid():N}", categoryId });
        subject.StatusCode.Should().Be(HttpStatusCode.Created);
        var subjectId = await ReadId(subject);
        (await client.DeleteAsync($"/api/v1/admin/categories/{categoryId}")).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await client.PutAsJsonAsync($"/api/v1/admin/subjects/{subjectId}", new { name = "Updated subject", categoryId, isActive = false })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.DeleteAsync($"/api/v1/admin/subjects/{subjectId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync("/api/v1/admin/subjects/trash")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsync($"/api/v1/admin/subjects/{subjectId}/restore", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.DeleteAsync($"/api/v1/admin/subjects/{subjectId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.DeleteAsync($"/api/v1/admin/categories/{categoryId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsync($"/api/v1/admin/categories/{categoryId}/restore", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PutAsJsonAsync($"/api/v1/admin/categories/{categoryId}", new { name, description = "Updated description", isActive = true })).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static async Task<Guid> ReadId(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("data").GetProperty("id").GetGuid();
    }
}

public class AdminEnrollmentSearchTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task AdminCanSearchArchivedPackageContracts_WithParticipantAndStatusScope_StudentCannotAccess()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (student, profile, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        student.FullName = "Nguyễn Thảo Vy";
        var booking = new Booking { Id = Guid.NewGuid(), StudentProfileId = profile.Id, TutorProfileId = tutor.Id, ServiceId = service.Id, SubjectId = service.SubjectId, TotalPrice = service.Price, TotalSessions = 3, SessionDurationMinutes = 60, CreatedAt = DateTime.UtcNow };
        booking.MarkPaid(DateTime.UtcNow);
        var contract = new Enrollment { Id = Guid.NewGuid(), BookingId = booking.Id, StudentProfileId = profile.Id, TutorProfileId = tutor.Id, ServiceId = service.Id, SubjectId = service.SubjectId, TotalPrice = service.Price, TotalSessions = 3, SessionDurationMinutes = 60 };
        contract.Activate();
        service.SoftDelete(admin.Id, DateTime.UtcNow);
        Db.Bookings.Add(booking); Db.Enrollments.Add(contract); await Db.SaveChangesAsync();
        SetCurrentUser(admin.Id, UserRole.Admin);
        using var client = Factory.CreateClient();
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(admin));
        var url = $"/api/v1/admin/enrollments?search=nguyen%20thao%20vy&participantUserId={student.Id}&status=Active&pageSize=1";
        var response = await client.GetAsync(url); response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var data = json.RootElement.GetProperty("data");
        data.GetProperty("totalCount").GetInt32().Should().Be(1);
        data.GetProperty("items")[0].GetProperty("id").GetGuid().Should().Be(contract.Id);
        var detail = await client.GetAsync($"/api/v1/enrollments/{contract.Id}");
        detail.StatusCode.Should().Be(HttpStatusCode.OK);
        using var detailJson = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        detailJson.RootElement.GetProperty("data").GetProperty("serviceArchived").GetBoolean().Should().BeTrue();
        (await client.GetAsync($"/api/v1/bookings/{booking.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        var wrong = await client.GetAsync($"/api/v1/admin/enrollments?search={contract.Id}&status=Cancelled");
        using var empty = JsonDocument.Parse(await wrong.Content.ReadAsStringAsync());
        empty.RootElement.GetProperty("data").GetProperty("totalCount").GetInt32().Should().Be(0);
        SetCurrentUser(student.Id, UserRole.Student);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(student));
        (await client.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}

public class AdminServiceReviewTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task AdminCanReviewDraftAndUnpublishWithReason_WithoutChangingContracts_AndSeeTutorOperations()
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (student, profile, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        service.Title = "Gói Toán nâng cao";
        var draft = new Service { Id = Guid.NewGuid(), TutorProfileId = tutor.Id, SubjectId = service.SubjectId, Title = "Draft package", Description = "Private draft content", Price = 100000, TotalSessions = 1, SessionDurationMinutes = 60 };
        Db.Services.Add(draft);
        var booking = new Booking { Id = Guid.NewGuid(), StudentProfileId = profile.Id, TutorProfileId = tutor.Id, ServiceId = service.Id, SubjectId = service.SubjectId, TotalPrice = service.Price, TotalSessions = 3, SessionDurationMinutes = 60, CreatedAt = DateTime.UtcNow };
        booking.MarkPaid(DateTime.UtcNow);
        var enrollment = new Enrollment { Id = Guid.NewGuid(), BookingId = booking.Id, StudentProfileId = profile.Id, TutorProfileId = tutor.Id, ServiceId = service.Id, SubjectId = service.SubjectId, TotalPrice = service.Price, TotalSessions = 3, SessionDurationMinutes = 60 };
        enrollment.Activate(); Db.Bookings.Add(booking); Db.Enrollments.Add(enrollment); await Db.SaveChangesAsync();
        SetCurrentUser(admin.Id, UserRole.Admin);
        var user = await SendAsync(new GetAdminUserByIdQuery(tutorUser.Id));
        user.TutorProfile!.PublishedServices.Should().Be(1); user.TutorProfile.ActiveEnrollments.Should().Be(1);
        user.TutorProfile.ApplicationId.Should().NotBeNull();
        using var client = Factory.CreateClient();
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(admin));
        (await client.GetAsync($"/api/v1/admin/services/{draft.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        var list = await client.GetAsync($"/api/v1/admin/services?search=goi%20toan&tutorUserId={tutorUser.Id}&status=Published&pageSize=1");
        using var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("data").GetProperty("totalCount").GetInt32().Should().Be(1);
        var action = $"/api/v1/admin/services/{service.Id}/force-unpublish";
        (await client.PostAsJsonAsync(action, new { reason = "" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.PostAsJsonAsync(action, new { reason = "Verified policy violation in package description" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsJsonAsync(action, new { reason = "Repeated request should not change records" })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await Db.Services.AsNoTracking().SingleAsync(s => s.Id == service.Id)).Status.Should().Be(ServiceStatus.SuspendedByAdmin);
        (await Db.Enrollments.AsNoTracking().SingleAsync(e => e.Id == enrollment.Id)).Status.Should().Be(EnrollmentStatus.Active);
        (await Db.AuditLogs.AsNoTracking().SingleAsync(a => a.EntityId == service.Id.ToString() && a.Action == "SERVICE_FORCE_UNPUBLISHED")).NewValuesJson.Should().Contain("Verified policy violation");

        // Tutor cannot self-republish a service suspended by Admin.
        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        var tutorRepublish = () => SendAsync(new PublishServiceCommand(service.Id));
        await tutorRepublish.Should().ThrowAsync<InvalidOperationException>().WithMessage("*suspended by an administrator*");

        // Admin unsuspends the service -> moves to Unpublished + audit log -> Tutor can republish.
        SetCurrentUser(admin.Id, UserRole.Admin);
        (await client.PostAsJsonAsync($"/api/v1/admin/services/{service.Id}/unsuspend", new { reason = "Content corrected" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Db.Services.AsNoTracking().SingleAsync(s => s.Id == service.Id)).Status.Should().Be(ServiceStatus.Unpublished);
        (await Db.AuditLogs.AsNoTracking().SingleAsync(a => a.EntityId == service.Id.ToString() && a.Action == "SERVICE_UNSUSPENDED")).NewValuesJson.Should().Contain("Content corrected");

        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        var republished = await SendAsync(new PublishServiceCommand(service.Id));
        republished.Status.Should().Be(ServiceStatus.Published.ToString());

        SetCurrentUser(admin.Id, UserRole.Admin);
        (await client.GetAsync($"/api/v1/admin/services/{service.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        SetCurrentUser(student.Id, UserRole.Student);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(student));
        (await client.GetAsync($"/api/v1/admin/services/{draft.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.GetAsync("/api/v1/admin/services")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task AdminApproveAndRejectTutorApplications_WriteAuditLogsInSameTransaction()
    {
        var (_, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);

        var applicantA = new User { Id = Guid.NewGuid(), Email = $"app-a.{Guid.NewGuid():N}@test.local", PasswordHash = SeedHelper.DemoPasswordHash, FullName = "Applicant A", Role = UserRole.Tutor, Status = AccountStatus.Active, CreatedAt = DateTime.UtcNow };
        var applicantB = new User { Id = Guid.NewGuid(), Email = $"app-b.{Guid.NewGuid():N}@test.local", PasswordHash = SeedHelper.DemoPasswordHash, FullName = "Applicant B", Role = UserRole.Tutor, Status = AccountStatus.Active, CreatedAt = DateTime.UtcNow };
        var appA = new TutorApplication { Id = Guid.NewGuid(), UserId = applicantA.Id, Bio = "Bio A", Education = "Edu A", ExperienceYears = 2, SubmittedAt = DateTime.UtcNow };
        var appB = new TutorApplication { Id = Guid.NewGuid(), UserId = applicantB.Id, Bio = "Bio B", Education = "Edu B", ExperienceYears = 1, SubmittedAt = DateTime.UtcNow };

        Db.Users.AddRange(applicantA, applicantB);
        Db.TutorApplications.AddRange(appA, appB);
        await Db.SaveChangesAsync();

        SetCurrentUser(admin.Id, UserRole.Admin);

        await SendAsync(new ApproveTutorApplicationCommand(appA.Id));
        await SendAsync(new RejectTutorApplicationCommand(appB.Id, "Missing teaching certificate"));

        var approveLog = await Db.AuditLogs.AsNoTracking()
            .SingleOrDefaultAsync(a => a.EntityName == "TutorApplication" && a.EntityId == appA.Id.ToString() && a.Action == "TutorApplicationApproved");
        approveLog.Should().NotBeNull();
        approveLog!.UserId.Should().Be(admin.Id);

        var rejectLog = await Db.AuditLogs.AsNoTracking()
            .SingleOrDefaultAsync(a => a.EntityName == "TutorApplication" && a.EntityId == appB.Id.ToString() && a.Action == "TutorApplicationRejected");
        rejectLog.Should().NotBeNull();
        rejectLog!.UserId.Should().Be(admin.Id);
        rejectLog.NewValuesJson.Should().Contain("Missing teaching certificate");
    }
}

public class AdminUserReviewTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task Review_UsesGlobalCounts_RealSecurityData_AndPersistedDisciplineAudit()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (student, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var lockoutStore = Scope.ServiceProvider.GetRequiredService<TutorHub.Application.Abstractions.Authentication.ILoginLockoutStore>();
        await lockoutStore.RecordFailureAsync(student.Id, maxFailedAttempts: 5, lockoutDuration: TimeSpan.FromMinutes(15));
        await lockoutStore.RecordFailureAsync(student.Id, maxFailedAttempts: 5, lockoutDuration: TimeSpan.FromMinutes(15));
        SetCurrentUser(admin.Id, UserRole.Admin);
        var counts = await SendAsync(new GetAdminUserSummaryQuery());
        counts.Total.Should().Be(counts.Active + counts.Suspended + counts.Banned);
        var found = await SendAsync(new GetAdminUsersQuery(Search: student.Id.ToString(), PageSize: 1));
        found.Items.Should().ContainSingle(u => u.Id == student.Id);
        var before = await SendAsync(new GetAdminUserByIdQuery(student.Id));
        before.AccessFailedCount.Should().Be(2);
        before.LockoutEndAt.Should().BeNull();
        before.DisciplineHistory.Should().BeEmpty();
        await SendAsync(new SuspendUserCommand(student.Id, "Reviewed inappropriate conduct with supporting evidence."));
        var detail = await SendAsync(new GetAdminUserByIdQuery(student.Id));
        detail.Status.Should().Be(AccountStatus.Suspended);
        detail.DisciplineHistory.Should().ContainSingle(a => a.Action == "USER_SUSPENDED" && a.AdminName == admin.FullName && a.Reason!.Contains("supporting evidence"));
        var after = await SendAsync(new GetAdminUserSummaryQuery());
        after.Total.Should().Be(counts.Total);
        after.Suspended.Should().Be(counts.Suspended + 1);
        var self = () => SendAsync(new SuspendUserCommand(admin.Id, "Cannot suspend current administrator"));
        await self.Should().ThrowAsync<ConflictException>();
    }
}
