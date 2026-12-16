using FluentAssertions;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using Xunit;

namespace TutorHub.Domain.UnitTests.Entities;

public class SoftDeleteEntityTests
{
    [Fact]
    public void Category_SoftDelete_SetsPropertiesAndDeactivatesUsingInjectedTime()
    {
        // Arrange
        var category = new Category
        {
            Id = Guid.NewGuid(),
            Name = "Toán Học",
            IsActive = true
        };
        var adminId = Guid.NewGuid();
        var now = new DateTime(2030, 6, 1, 10, 30, 0, DateTimeKind.Utc);

        // Act
        category.SoftDelete(adminId, now);

        // Assert
        category.IsDeleted.Should().BeTrue();
        category.DeletedAt.Should().Be(now);
        category.DeletedByUserId.Should().Be(adminId);
        category.IsActive.Should().BeFalse();
    }

    [Fact]
    public void Category_SoftDelete_WhenAlreadyDeleted_IsIdempotent()
    {
        // Arrange
        var category = new Category
        {
            Id = Guid.NewGuid(),
            Name = "Toán Học",
            IsActive = true
        };
        var adminId1 = Guid.NewGuid();
        var firstDeleteAt = new DateTime(2030, 6, 1, 10, 0, 0, DateTimeKind.Utc);
        category.SoftDelete(adminId1, firstDeleteAt);

        // Act
        var adminId2 = Guid.NewGuid();
        category.SoftDelete(adminId2, firstDeleteAt.AddHours(1));

        // Assert: preserves first deletion audit values
        category.DeletedByUserId.Should().Be(adminId1);
        category.DeletedAt.Should().Be(firstDeleteAt);
    }

    [Fact]
    public void Category_Restore_ResetsAuditPropertiesAndActivates()
    {
        // Arrange
        var category = new Category
        {
            Id = Guid.NewGuid(),
            Name = "Toán Học",
            IsActive = true
        };
        category.SoftDelete(Guid.NewGuid(), new DateTime(2030, 6, 1, 10, 0, 0, DateTimeKind.Utc));

        // Act
        category.Restore();

        // Assert
        category.IsDeleted.Should().BeFalse();
        category.DeletedAt.Should().BeNull();
        category.DeletedByUserId.Should().BeNull();
        category.IsActive.Should().BeTrue();
    }

    [Fact]
    public void Subject_SoftDelete_And_Restore_WorkAsExpected()
    {
        // Arrange
        var subject = new Subject
        {
            Id = Guid.NewGuid(),
            Name = "Đại số 10",
            CategoryId = Guid.NewGuid(),
            IsActive = true
        };
        var adminId = Guid.NewGuid();
        var deletedAt = new DateTime(2030, 6, 2, 8, 15, 0, DateTimeKind.Utc);

        // Act - Soft Delete
        subject.SoftDelete(adminId, deletedAt);

        // Assert
        subject.IsDeleted.Should().BeTrue();
        subject.DeletedAt.Should().Be(deletedAt);
        subject.DeletedByUserId.Should().Be(adminId);
        subject.IsActive.Should().BeFalse();

        // Act - Restore
        subject.Restore();

        // Assert
        subject.IsDeleted.Should().BeFalse();
        subject.DeletedAt.Should().BeNull();
        subject.DeletedByUserId.Should().BeNull();
        subject.IsActive.Should().BeTrue();
    }

    [Fact]
    public void Service_SoftDelete_And_Restore_WorkAsExpected()
    {
        // Arrange
        var service = new Service
        {
            Id = Guid.NewGuid(),
            Title = "Gia sư Toán 10",
            TutorProfileId = Guid.NewGuid(),
            SubjectId = Guid.NewGuid()
        };
        service.Publish();
        var adminId = Guid.NewGuid();
        var deletedAt = new DateTime(2030, 6, 3, 9, 0, 0, DateTimeKind.Utc);
        var restoredAt = deletedAt.AddHours(2);

        // Act - Soft Delete
        service.SoftDelete(adminId, deletedAt);

        // Assert
        service.IsDeleted.Should().BeTrue();
        service.DeletedAt.Should().Be(deletedAt);
        service.DeletedByUserId.Should().Be(adminId);
        service.Status.Should().Be(ServiceStatus.Unpublished);
        service.UpdatedAt.Should().Be(deletedAt);

        // Act - Restore
        service.Restore(restoredAt);

        // Assert
        service.IsDeleted.Should().BeFalse();
        service.DeletedAt.Should().BeNull();
        service.DeletedByUserId.Should().BeNull();
        service.UpdatedAt.Should().Be(restoredAt);
    }
}
