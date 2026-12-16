using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Common.Security;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Bookings.CancelBooking;
using TutorHub.Application.Features.PlatformSettings.AdminGetPlatformRevenueAnalytics;
using TutorHub.Domain.Enums;
using TutorHub.Domain.Entities;

namespace TutorHub.Api.IntegrationTests;

public class StudentReportWorkflowTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Theory]
    [InlineData("booking-first")]
    [InlineData("review-first")]
    [InlineData("concurrent")]
    public async Task BookingAndReviewReports_ShareOneOpenSlotPerReporter(string order)
    {
        var (tutorUser, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, student, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        SetCurrentUser(studentUser.Id, UserRole.Student);
        var created = await SendAsync(new CreateBookingCommand(service.Id));
        var booking = await Db.Bookings.SingleAsync(b => b.Id == created.Id);
        booking.MarkPaid(DateTime.UtcNow);
        var enrollment = new Enrollment
        {
            Id = Guid.NewGuid(), BookingId = booking.Id, StudentProfileId = student.Id,
            TutorProfileId = tutor.Id, ServiceId = service.Id, SubjectId = service.SubjectId,
            TotalPrice = service.Price, TotalSessions = 1, SessionDurationMinutes = 60
        };
        enrollment.Activate();
        var review = Review.Create(enrollment.Id, 1, "Offensive review");
        review.Id = Guid.NewGuid();
        Db.Enrollments.Add(enrollment);
        Db.Reviews.Add(review);
        await Db.SaveChangesAsync();

        using var client = Factory.CreateClient();
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(tutorUser));
        var bookingUrl = $"/api/v1/bookings/{booking.Id}/reports";
        var reviewUrl = $"/api/v1/reviews/{review.Id}/report";
        var body = new { description = "Inappropriate conduct during this enrollment." };
        if (order == "concurrent")
        {
            var results = await Task.WhenAll(client.PostAsJsonAsync(bookingUrl, body), client.PostAsJsonAsync(reviewUrl, body));
            results.Select(r => r.StatusCode).Should().BeEquivalentTo([HttpStatusCode.Created, HttpStatusCode.Conflict]);
        }
        else
        {
            var (first, second) = order == "booking-first" ? (bookingUrl, reviewUrl) : (reviewUrl, bookingUrl);
            (await client.PostAsJsonAsync(first, body)).StatusCode.Should().Be(HttpStatusCode.Created);
            (await client.PostAsJsonAsync(second, body)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        }

        var open = await Db.Reports.SingleAsync(r => r.BookingId == booking.Id && r.Status == ReportStatus.Open);
        open.ReporterUserId.Should().Be(tutorUser.Id);
        SetCurrentUser(studentUser.Id, UserRole.Student);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(studentUser));
        (await client.PostAsJsonAsync(bookingUrl, body)).StatusCode.Should().Be(HttpStatusCode.Created);

        open.Resolve(ReportDecision.WarningIssued, "Warning issued after verification.", admin.Id);
        await Db.SaveChangesAsync();
        SetCurrentUser(tutorUser.Id, UserRole.Tutor);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(tutorUser));
        (await client.PostAsJsonAsync(reviewUrl, body)).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task StudentCreatesReport_SeesPersistedResolution_AndOtherUsersCannotAccessIt()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (student, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        SetCurrentUser(student.Id, UserRole.Student);
        var booking = await SendAsync(new CreateBookingCommand(service.Id));
        using var client = Factory.CreateClient();
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(student));
        const string description = "Inappropriate conduct while discussing our lessons.";
        var url = $"/api/v1/bookings/{booking.Id}/reports";
        (await client.PostAsJsonAsync(url, new { description })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await SendAsync(new CancelBookingCommand(booking.Id, "No longer proceeding with this booking"));
        (await client.PostAsJsonAsync(url, new { description = "short" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var response = await client.PostAsJsonAsync(url, new { description });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        using var created = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var id = created.RootElement.GetProperty("data").GetProperty("id").GetGuid();
        (await client.PostAsJsonAsync(url, new { description })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await client.GetAsync("/api/v1/admin/trust-reports")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        SetCurrentUser(admin.Id, UserRole.Admin);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(admin));
        (await client.GetAsync("/api/v1/admin/trust-reports?status=Open")).StatusCode.Should().Be(HttpStatusCode.OK);
        var searched = await client.GetAsync($"/api/v1/admin/trust-reports?search={id}&status=Open");
        searched.StatusCode.Should().Be(HttpStatusCode.OK);
        using var searchJson = JsonDocument.Parse(await searched.Content.ReadAsStringAsync());
        searchJson.RootElement.GetProperty("data").GetProperty("totalCount").GetInt32().Should().Be(1);
        searchJson.RootElement.GetProperty("data").GetProperty("items")[0].GetProperty("id").GetGuid().Should().Be(id);
        var unmatched = await client.GetAsync($"/api/v1/admin/trust-reports?search={Guid.NewGuid()}");
        using var unmatchedJson = JsonDocument.Parse(await unmatched.Content.ReadAsStringAsync());
        unmatchedJson.RootElement.GetProperty("data").GetProperty("totalCount").GetInt32().Should().Be(0);
        (await client.GetAsync($"/api/v1/admin/trust-reports/{id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        var verdict = new { decision = "WarningIssued", resolution = "The reported account has received a warning." };
        (await client.PostAsJsonAsync($"/api/v1/admin/trust-reports/{id}/resolve", verdict)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsJsonAsync($"/api/v1/admin/trust-reports/{id}/resolve", verdict)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        SetCurrentUser(student.Id, UserRole.Student);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(student));
        var history = await client.GetAsync("/api/v1/reports/me");
        history.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = JsonDocument.Parse(await history.Content.ReadAsStringAsync());
        var item = json.RootElement.GetProperty("data").GetProperty("items").EnumerateArray().Single();
        item.GetProperty("id").GetGuid().Should().Be(id);
        item.GetProperty("description").GetString().Should().Be(description);
        item.GetProperty("status").GetString().Should().Be("Resolved");
        item.GetProperty("resolution").GetString().Should().Contain("received a warning");

        var focused = await client.GetAsync($"/api/v1/reports/me?reportId={id}");
        using var focusedJson = JsonDocument.Parse(await focused.Content.ReadAsStringAsync());
        focusedJson.RootElement.GetProperty("data").GetProperty("items").GetArrayLength().Should().Be(1);

        var (_, otherTutor, otherAdmin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (outsider, _, _) = await SeedHelper.SeedMarketplaceAsync(Db, otherTutor, otherAdmin.Id);
        SetCurrentUser(outsider.Id, UserRole.Student);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(outsider));
        (await client.PostAsJsonAsync(url, new { description })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var privateHistory = await client.GetAsync($"/api/v1/reports/me?reportId={id}");
        using var privateJson = JsonDocument.Parse(await privateHistory.Content.ReadAsStringAsync());
        privateJson.RootElement.GetProperty("data").GetProperty("items").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task DirectReport_BlocksDuplicateOpenReportOnSameUser_WhileAllowingDistinctBookingReports()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (student, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        SetCurrentUser(student.Id, UserRole.Student);

        var booking1 = await SendAsync(new CreateBookingCommand(service.Id));
        await SendAsync(new CancelBookingCommand(booking1.Id, "Cancelled first booking for testing"));
        var booking2 = await SendAsync(new CreateBookingCommand(service.Id));
        await SendAsync(new CancelBookingCommand(booking2.Id, "Cancelled second booking for testing"));

        using var client = Factory.CreateClient();
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(student));

        var directUrl = $"/api/v1/users/{tutor.UserId}/report";
        (await client.PostAsJsonAsync(directUrl, new { reason = "Direct user conduct report description." })).StatusCode.Should().Be(HttpStatusCode.Created);
        (await client.PostAsJsonAsync(directUrl, new { reason = "Second open direct report should conflict." })).StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Two distinct booking reports against the same tutor must still succeed because BookingId IS NOT NULL.
        (await client.PostAsJsonAsync($"/api/v1/bookings/{booking1.Id}/reports", new { description = "Booking 1 conduct issue description." })).StatusCode.Should().Be(HttpStatusCode.Created);
        (await client.PostAsJsonAsync($"/api/v1/bookings/{booking2.Id}/reports", new { description = "Booking 2 conduct issue description." })).StatusCode.Should().Be(HttpStatusCode.Created);

        // PostgreSQL GroupBy/SumAsync/Select revenue analytics executes cleanly.
        SetCurrentUser(admin.Id, UserRole.Admin);
        var analytics = await SendAsync(new AdminGetPlatformRevenueAnalyticsQuery());
        analytics.Should().NotBeNull();
    }
}
