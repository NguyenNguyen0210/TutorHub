using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Features.Bookings.CreateBooking;
using TutorHub.Application.Features.Bookings.DTOs;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Features.Enrollments.DTOs;
using TutorHub.Application.Features.Enrollments.GetEnrollmentById;
using TutorHub.Domain.Entities;
using TutorHub.Infrastructure.Persistence;

namespace TutorHub.Api.IntegrationTests;

public class EnrollmentDetailContractTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task OpenApi_DescribesDetailSeparatelyFromCancellation()
    {
        using var host = new ApiBootFactory();
        using var client = host.CreateClient();
        var document = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");
        var schemas = document.GetProperty("components").GetProperty("schemas");
        var detail = schemas.GetProperty(typeof(EnrollmentDetailDto).ToString()).GetProperty("properties");
        Assert.True(detail.TryGetProperty("sessions", out _));
        Assert.True(detail.TryGetProperty("refundedAmount", out _));
        var mutation = schemas.GetProperty(typeof(EnrollmentDto).ToString()).GetProperty("properties");
        Assert.False(mutation.TryGetProperty("refundedAmount", out _));
    }

    [Fact]
    public async Task Detail_MatchesParticipantSummary_AfterPayoutAndPartialCancellation()
    {
        var (tutor, profile, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (student, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, profile, admin.Id);
        tutor.AvatarUrl = "https://example.test/avatar.png";
        SetCurrentUser(student.Id, student.Role);
        var created = await SendAsync(new CreateBookingCommand(service.Id));
        var booking = await Db.Bookings.Include(b => b.StudentProfile).Include(b => b.TutorProfile)
            .SingleAsync(b => b.Id == created.Id);
        var activation = Scope.ServiceProvider.GetRequiredService<IEnrollmentActivationService>();
        var enrollment = await activation.ActivateAsync(booking, DateTime.UtcNow, CancellationToken.None);
        booking.MarkPaid(DateTime.UtcNow);
        await Db.SaveChangesAsync();

        using var client = Factory.CreateClient();
        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        void SignIn(User actor)
        {
            SetCurrentUser(actor.Id, actor.Role);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(actor));
        }

        const string list = "/api/v1/enrollments";
        var url = $"{list}/{enrollment.Id}";
        async Task<JsonElement> Detail() => (await client.GetFromJsonAsync<JsonElement>(url)).GetProperty("data");

        SignIn(student);
        var before = await Detail();
        Assert.Equal(0m, before.GetProperty("releasedAmount").GetDecimal());
        Assert.Equal(0m, before.GetProperty("refundedAmount").GetDecimal());
        await AssertDetailQueryCount(enrollment.Id);
        var first = await Db.Sessions.SingleAsync(s => s.EnrollmentId == enrollment.Id && s.SessionNumber == 1);
        await SeedHelper.CompleteAndReleasePayoutAsync(Db, first);
        using var cancel = await client.PostAsJsonAsync($"{url}/cancel", new { reason = "Changed study schedule" });
        cancel.EnsureSuccessStatusCode();
        var mutation = (await cancel.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        string[] added = ["studentName", "tutorName", "studentAvatarUrl", "tutorAvatarUrl", "releasedAmount", "refundedAmount"];
        foreach (var key in added) Assert.False(mutation.TryGetProperty(key, out _));

        foreach (var actor in new[] { student, tutor, admin })
        {
            SignIn(actor);
            var detail = await Detail();
            Assert.Equal(enrollment.Id, detail.GetProperty("id").GetGuid());
            Assert.Equal(3, detail.GetProperty("sessions").GetArrayLength());
            Assert.Equal(first.SessionPrice, detail.GetProperty("releasedAmount").GetDecimal());
            Assert.Equal(service.Price - first.SessionPrice, detail.GetProperty("refundedAmount").GetDecimal());
            Assert.False(detail.TryGetProperty("studentEmail", out _));
            Assert.False(detail.TryGetProperty("tutorEmail", out _));
            if (actor == admin) continue;
            var page = await client.GetFromJsonAsync<JsonElement>(list);
            var summary = page.GetProperty("data").GetProperty("items").EnumerateArray()
                .Single(item => item.GetProperty("id").GetGuid() == enrollment.Id);
            foreach (var key in added) Assert.True(JsonElement.DeepEquals(summary.GetProperty(key), detail.GetProperty(key)), key);
        }

        service.SoftDelete(admin.Id, DateTime.UtcNow);
        await Db.SaveChangesAsync();
        Assert.True((await Detail()).GetProperty("serviceArchived").GetBoolean());
        var (outsider, _, _) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        SignIn(outsider);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{list}/{Guid.NewGuid()}")).StatusCode);
    }

    private async Task AssertDetailQueryCount(Guid id)
    {
        var commands = 0;
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(IntegrationWebApplicationFactory.IntegrationConnectionString)
            .LogTo(_ => commands++, [RelationalEventId.CommandExecuted]);
        await using var db = new AppDbContext(options.Options);
        var handler = new GetEnrollmentByIdQueryHandler(db, Factory.CurrentUser);
        await handler.Handle(new GetEnrollmentByIdQuery(id), CancellationToken.None);
        Assert.InRange(commands, 1, 2); // Contract with sessions, plus at most one aggregate.
    }
}
