using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Auth.Login;
using TutorHub.Application.Features.Categories;
using TutorHub.Application.Features.Categories.CreateCategory;
using TutorHub.Application.Features.Categories.GetPublicCategories;
using TutorHub.Application.Features.Categories.UpdateCategory;
using TutorHub.Application.Features.Subjects.CreateSubject;
using TutorHub.Application.Features.Subjects.GetPublicSubjects;
using TutorHub.Application.Features.Users.GetAdminUserById;
using TutorHub.Domain.Enums;
using TutorHub.Infrastructure.Redis;

namespace TutorHub.Api.IntegrationTests;

public class RedisLockoutAndCatalogCacheIntegrationTests(IntegrationWebApplicationFactory factory)
    : IntegrationTestBase(factory)
{
    [Fact]
    public async Task LoginLockout_LocksAtomicallyInRedis_ReflectsInAdminDetail_AndResetsOnSuccess()
    {
        var (user, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var hasher = Scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        const string password = "StrongPassword123!";
        user.PasswordHash = hasher.HashPassword(password);
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        // 10 parallel wrong-password attempts must lock the account cleanly in Redis.
        var wrongAttempts = await Task.WhenAll(Enumerable.Range(0, 10).Select(async _ =>
        {
            try
            {
                await SendAsync(new LoginCommand(user.Email, "WrongPass123!"));
                return true;
            }
            catch (UnauthorizedException)
            {
                return false;
            }
        }));
        wrongAttempts.Should().AllBeEquivalentTo(false);

        // Correct password is now rejected while locked out in Redis.
        var lockedAttempt = () => SendAsync(new LoginCommand(user.Email, password));
        await lockedAttempt.Should().ThrowAsync<UnauthorizedException>();

        // Admin user detail reads live lockout state from Redis.
        SetCurrentUser(admin.Id, UserRole.Admin);
        var adminDetail = await SendAsync(new GetAdminUserByIdQuery(user.Id));
        adminDetail.LockoutEndAt.Should().NotBeNull();
        adminDetail.LockoutEndAt!.Value.Should().BeAfter(DateTime.UtcNow);

        // Resetting lockout allows clean sign-in and leaves zero lockout keys.
        var lockoutStore = Scope.ServiceProvider.GetRequiredService<ILoginLockoutStore>();
        await lockoutStore.ResetAsync(user.Id);

        var auth = await SendAsync(new LoginCommand(user.Email, password));
        auth.AccessToken.Should().NotBeNullOrWhiteSpace();
        (await lockoutStore.GetStateAsync(user.Id)).Should().Be(LoginLockoutState.None);
    }

    [Fact]
    public async Task PublicCatalog_CachesInRedis_InvalidatesOnAdminMutations_AndPreservesVietnameseSearch()
    {
        var (_, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var redis = Factory.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        var prefix = Factory.Services.GetRequiredService<IOptions<RedisOptions>>().Value.NormalizedInstancePrefix;
        var categoriesRedisKey = $"{prefix}{CatalogCacheKeys.PublicCategories}";
        var subjectsRedisKey = $"{prefix}{CatalogCacheKeys.PublicSubjects}";

        // 1. Admin creates a category & subject -> invalidates cache cleanly.
        var uniqueSuffix = Guid.NewGuid().ToString("N")[..8];
        var createdCategory = await SendAsAsync(admin.Id, UserRole.Admin,
            new CreateCategoryCommand($"Khoa học {uniqueSuffix}", "Mô tả ban đầu"));
        var createdSubject = await SendAsAsync(admin.Id, UserRole.Admin,
            new CreateSubjectCommand($"Toán đại số {uniqueSuffix}", createdCategory.Id));

        // 2. First public reads populate both Redis cache keys.
        var categories = await SendAsync(new GetPublicCategoriesQuery());
        categories.Should().Contain(c => c.Id == createdCategory.Id && c.Subjects.Any(s => s.Id == createdSubject.Id));
        (await redis.KeyExistsAsync(categoriesRedisKey)).Should().BeTrue();

        var subjects = await SendAsync(new GetPublicSubjectsQuery(CategoryId: createdCategory.Id, PageNumber: 1, PageSize: 20));
        subjects.Items.Should().ContainSingle(s => s.Id == createdSubject.Id);
        (await redis.KeyExistsAsync(subjectsRedisKey)).Should().BeTrue();

        // 3. Admin renames category -> invalidates both Redis keys immediately.
        var renamed = $"Khoa học nâng cao {uniqueSuffix}";
        await SendAsAsync(admin.Id, UserRole.Admin,
            new UpdateCategoryCommand(createdCategory.Id, renamed, "Mô tả mới", IsActive: true));

        (await redis.KeyExistsAsync(categoriesRedisKey)).Should().BeFalse();
        (await redis.KeyExistsAsync(subjectsRedisKey)).Should().BeFalse();

        // 4. Subsequent public reads see the updated category name immediately.
        var refreshedCategories = await SendAsync(new GetPublicCategoriesQuery());
        refreshedCategories.Should().Contain(c => c.Id == createdCategory.Id && c.Name == renamed);

        var refreshedSubjects = await SendAsync(new GetPublicSubjectsQuery(CategoryId: createdCategory.Id));
        refreshedSubjects.Items.Should().ContainSingle(s => s.Id == createdSubject.Id && s.CategoryName == renamed);

        // 5. Vietnamese diacritic-insensitive search bypasses cache and matches PostgreSQL unaccent.
        var searchResult = await SendAsync(new GetPublicSubjectsQuery(Search: $"toan dai so {uniqueSuffix}"));
        searchResult.Items.Should().ContainSingle(s => s.Id == createdSubject.Id);
    }
}
