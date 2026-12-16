using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Idempotency;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Application.Features.Categories.RestoreCategory;
using TutorHub.Application.UnitTests.TestHelpers;
using TutorHub.Domain.Entities;
using TutorHub.Infrastructure.Persistence;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Admin.Categories;

public class RestoreCategoryCommandHandlerTests
{
    private static (AppDbContext Context, StubCurrentUserService CurrentUser, Mock<IAuditLogService> AuditLogMock) CreateTestEnv()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        var currentUser = new StubCurrentUserService();
        currentUser.Set(Guid.NewGuid());
        var clock = StubClock.Instance;
        var auditLogMock = new Mock<IAuditLogService>();

        var context = new AppDbContext(options, currentUser, clock);
        return (context, currentUser, auditLogMock);
    }

    [Fact]
    public async Task Handle_WhenCategoryNotFound_ThrowsNotFoundException()
    {
        var (context, currentUser, auditLogMock) = CreateTestEnv();
        var handler = new RestoreCategoryCommandHandler(context, currentUser, auditLogMock.Object);

        var act = () => handler.Handle(new RestoreCategoryCommand(Guid.NewGuid()), CancellationToken.None);

        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task Handle_WhenCategoryNotDeleted_ThrowsConflictException()
    {
        var (context, currentUser, auditLogMock) = CreateTestEnv();
        var activeCategory = new Category { Id = Guid.NewGuid(), Name = "Toán Học", IsDeleted = false };
        context.Categories.Add(activeCategory);
        await context.SaveChangesAsync();

        var handler = new RestoreCategoryCommandHandler(context, currentUser, auditLogMock.Object);
        var act = () => handler.Handle(new RestoreCategoryCommand(activeCategory.Id), CancellationToken.None);

        await act.Should().ThrowAsync<ConflictException>()
            .WithMessage("*not in trash*");
    }

    [Fact]
    public async Task Handle_WhenDuplicateActiveNameExists_ThrowsConflictException()
    {
        var (context, currentUser, auditLogMock) = CreateTestEnv();

        // One deleted category named "Vật Lý"
        var deletedCategory = new Category
        {
            Id = Guid.NewGuid(),
            Name = "Vật Lý",
            IsDeleted = true,
            DeletedAt = DateTime.UtcNow
        };

        // Another active category created later with the same name "Vật Lý"
        var activeCategory = new Category
        {
            Id = Guid.NewGuid(),
            Name = "Vật Lý",
            IsDeleted = false
        };

        context.Categories.AddRange(deletedCategory, activeCategory);
        await context.SaveChangesAsync();

        var handler = new RestoreCategoryCommandHandler(context, currentUser, auditLogMock.Object);
        var act = () => handler.Handle(new RestoreCategoryCommand(deletedCategory.Id), CancellationToken.None);

        await act.Should().ThrowAsync<ConflictException>()
            .WithMessage("*already exists*");
    }

    [Fact]
    public async Task Handle_WhenValid_RestoresCategoryAndLogsPreRestoreAuditSnapshot()
    {
        var (context, currentUser, auditLogMock) = CreateTestEnv();
        var adminId = currentUser.UserId!.Value;
        var deletedAt = new DateTime(2030, 5, 10, 8, 0, 0, DateTimeKind.Utc);
        var deletedBy = Guid.NewGuid();

        object? capturedOldValues = null;
        auditLogMock.Setup(a => a.LogAsync(
                "CATEGORY_RESTORED",
                "Category",
                It.IsAny<string>(),
                adminId,
                It.IsAny<object?>(),
                It.IsAny<object?>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .Callback<string, string, string?, Guid?, object?, object?, string?, string?, string?, CancellationToken>(
                (_, _, _, _, oldVals, _, _, _, _, _) => capturedOldValues = oldVals)
            .Returns(Task.CompletedTask);

        var deletedCategory = new Category
        {
            Id = Guid.NewGuid(),
            Name = "Hóa Học",
            IsDeleted = true,
            DeletedAt = deletedAt,
            DeletedByUserId = deletedBy,
            IsActive = false
        };
        context.Categories.Add(deletedCategory);
        await context.SaveChangesAsync();

        var handler = new RestoreCategoryCommandHandler(context, currentUser, auditLogMock.Object);

        // Act
        var result = await handler.Handle(new RestoreCategoryCommand(deletedCategory.Id), CancellationToken.None);

        // Assert DTO
        result.Should().NotBeNull();
        result.Id.Should().Be(deletedCategory.Id);
        result.IsDeleted.Should().BeFalse();
        result.IsActive.Should().BeTrue();

        // Assert DB state
        var restored = await context.Categories.FirstOrDefaultAsync(c => c.Id == deletedCategory.Id);
        restored.Should().NotBeNull();
        restored!.IsDeleted.Should().BeFalse();
        restored.DeletedAt.Should().BeNull();
        restored.DeletedByUserId.Should().BeNull();

        // Assert Audit Log captured pre-restore DeletedAt and DeletedByUserId (not null)
        capturedOldValues.Should().NotBeNull();
        var oldValuesType = capturedOldValues!.GetType();
        oldValuesType.GetProperty("IsDeleted")!.GetValue(capturedOldValues).Should().Be(true);
        oldValuesType.GetProperty("DeletedAt")!.GetValue(capturedOldValues).Should().Be(deletedAt);
        oldValuesType.GetProperty("DeletedByUserId")!.GetValue(capturedOldValues).Should().Be(deletedBy);
    }

    [Fact]
    public async Task Handle_WhenCaseInsensitiveDuplicateActiveNameExists_ThrowsConflictException()
    {
        var (context, currentUser, auditLogMock) = CreateTestEnv();

        var deletedCategory = new Category
        {
            Id = Guid.NewGuid(),
            Name = "Toán Học",
            IsDeleted = true,
            DeletedAt = DateTime.UtcNow
        };
        var activeCategory = new Category
        {
            Id = Guid.NewGuid(),
            Name = "toán học",
            IsDeleted = false
        };

        context.Categories.AddRange(deletedCategory, activeCategory);
        await context.SaveChangesAsync();

        var handler = new RestoreCategoryCommandHandler(context, currentUser, auditLogMock.Object);
        var act = () => handler.Handle(new RestoreCategoryCommand(deletedCategory.Id), CancellationToken.None);

        await act.Should().ThrowAsync<ConflictException>()
            .WithMessage("*already exists*");
    }

    [Fact]
    public void IsUniqueViolation_MatchesSqlStateAndConstraintNameAccurately()
    {
        var matching = new DbUpdateException("save failed", new FakePgException("23505", DbUpdateExceptionExtensions.CategoriesActiveNameIndex));
        var wrongConstraint = new DbUpdateException("save failed", new FakePgException("23505", "UX_Other_Constraint"));
        var wrongSqlState = new DbUpdateException("save failed", new FakePgException("23503", DbUpdateExceptionExtensions.CategoriesActiveNameIndex));

        matching.IsUniqueViolation(DbUpdateExceptionExtensions.CategoriesActiveNameIndex).Should().BeTrue();
        wrongConstraint.IsUniqueViolation(DbUpdateExceptionExtensions.CategoriesActiveNameIndex).Should().BeFalse();
        wrongSqlState.IsUniqueViolation(DbUpdateExceptionExtensions.CategoriesActiveNameIndex).Should().BeFalse();
    }

    private sealed class FakePgException(string sqlState, string constraintName) : Exception("db error")
    {
        public string SqlState { get; } = sqlState;
        public string ConstraintName { get; } = constraintName;
    }
}
