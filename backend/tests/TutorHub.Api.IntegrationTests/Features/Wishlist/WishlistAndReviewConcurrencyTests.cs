using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Reviews.AdminModerateReview;
using TutorHub.Application.Features.Wishlist.AddWishlistItem;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

public class WishlistAndReviewConcurrencyTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    [Fact]
    public async Task ConcurrentAdminReviewModeration_OnlyOneSucceedsAndWritesSingleAuditLog()
    {
        var (_, tutor, admin1) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, student, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin1.Id);
        var admin2 = new User
        {
            Id = Guid.NewGuid(),
            Email = $"admin2.{Guid.NewGuid():N}@test.local",
            PasswordHash = SeedHelper.DemoPasswordHash,
            FullName = "Second Admin",
            Role = UserRole.Admin,
            Status = AccountStatus.Active,
            CreatedAt = DateTime.UtcNow
        };
        Db.Users.Add(admin2);

        var booking = new Booking
        {
            Id = Guid.NewGuid(),
            StudentProfileId = student.Id,
            TutorProfileId = tutor.Id,
            ServiceId = service.Id,
            SubjectId = service.SubjectId,
            TotalPrice = service.Price,
            TotalSessions = 1,
            SessionDurationMinutes = 60,
            CreatedAt = DateTime.UtcNow
        };
        booking.MarkPaid(DateTime.UtcNow);
        var enrollment = new Enrollment
        {
            Id = Guid.NewGuid(),
            BookingId = booking.Id,
            StudentProfileId = student.Id,
            TutorProfileId = tutor.Id,
            ServiceId = service.Id,
            SubjectId = service.SubjectId,
            TotalPrice = service.Price,
            TotalSessions = 1,
            SessionDurationMinutes = 60
        };
        enrollment.Activate();
        var review = Review.Create(enrollment.Id, 1, "Abusive content to remove");
        review.Id = Guid.NewGuid();

        Db.Bookings.Add(booking);
        Db.Enrollments.Add(enrollment);
        Db.Reviews.Add(review);
        await Db.SaveChangesAsync();

        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        using var client1 = Factory.CreateClient();
        using var client2 = Factory.CreateClient();
        client1.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(admin1));
        client2.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(admin2));

        SetCurrentUser(admin1.Id, UserRole.Admin);

        async Task<HttpStatusCode> ModerateAsync(Guid actingAdminId, string reason)
        {
            using var scope = Factory.Services.CreateScope();
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            try
            {
                await sender.Send(new AdminModerateReviewCommand(review.Id, reason));
                return HttpStatusCode.OK;
            }
            catch (ConflictException)
            {
                return HttpStatusCode.Conflict;
            }
        }

        var results = await Task.WhenAll(
            ModerateAsync(admin1.Id, "Removed by admin 1"),
            ModerateAsync(admin2.Id, "Removed by admin 2"));

        results.Count(r => r == HttpStatusCode.OK).Should().Be(1);
        results.Count(r => r == HttpStatusCode.Conflict).Should().Be(1);

        var persistedReview = await Db.Reviews.AsNoTracking().SingleAsync(r => r.Id == review.Id);
        persistedReview.IsRemoved.Should().BeTrue();

        var auditLogs = await Db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityName == "Review" && a.EntityId == review.Id.ToString() && a.Action == "REVIEW_MODERATED")
            .ToListAsync();
        auditLogs.Should().HaveCount(1);
        _ = studentUser;
    }

    [Fact]
    public async Task WishlistPutAndDelete_AreIdempotentUnderConcurrency_AndSoftDeletedServiceIsMaskedAndRemovable()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (studentUser, _, service) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);

        var jwt = Scope.ServiceProvider.GetRequiredService<IJwtService>();
        using var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt.GenerateAccessToken(studentUser));
        SetCurrentUser(studentUser.Id, UserRole.Student);

        // Old POST /wishlist/toggle must be gone (no dual API).
        var legacyToggle = await client.PostAsync("/api/v1/wishlist/toggle", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));
        legacyToggle.StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);

        // Concurrent PUT saves succeed idempotently with exactly 1 row in PostgreSQL.
        async Task<bool> AddConcurrentAsync()
        {
            using var scope = Factory.Services.CreateScope();
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            var res = await sender.Send(new AddWishlistItemCommand(WishlistItemType.Service, service.Id));
            return res.IsFavorited;
        }

        var addResults = await Task.WhenAll(AddConcurrentAsync(), AddConcurrentAsync());
        addResults.Should().OnlyContain(x => x);
        (await Db.WishlistItems.AsNoTracking().CountAsync(w => w.UserId == studentUser.Id && w.ServiceId == service.Id))
            .Should().Be(1);

        // Soft-delete the service; GET /wishlist must not throw 500 and must mask private details.
        var trackedService = await Db.Services.SingleAsync(s => s.Id == service.Id);
        trackedService.SoftDelete(admin.Id, DateTime.UtcNow);
        await Db.SaveChangesAsync();

        var listResponse = await client.GetAsync("/api/v1/wishlist?type=Service&page=1&pageSize=10");
        listResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var listJson = JsonDocument.Parse(await listResponse.Content.ReadAsStringAsync());
        var item = listJson.RootElement.GetProperty("data").GetProperty("items")[0];
        item.GetProperty("isAvailable").GetBoolean().Should().BeFalse();
        item.GetProperty("title").GetString().Should().NotContain("Integration Package");
        item.GetProperty("price").GetDecimal().Should().Be(0);

        // User can always remove an unavailable/soft-deleted item via DELETE (ExecuteDeleteAsync on Postgres).
        var delete1 = await client.DeleteAsync($"/api/v1/wishlist/Service/{service.Id}");
        delete1.StatusCode.Should().Be(HttpStatusCode.OK);
        var delete2 = await client.DeleteAsync($"/api/v1/wishlist/Service/{service.Id}");
        delete2.StatusCode.Should().Be(HttpStatusCode.OK);
        (await Db.WishlistItems.AsNoTracking().CountAsync(w => w.UserId == studentUser.Id && w.ServiceId == service.Id))
            .Should().Be(0);
    }
}
