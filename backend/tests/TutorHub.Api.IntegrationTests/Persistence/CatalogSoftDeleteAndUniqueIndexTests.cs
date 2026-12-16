using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Categories.CreateCategory;
using TutorHub.Application.Features.Categories.DeleteCategory;
using TutorHub.Application.Features.Categories.RestoreCategory;
using TutorHub.Application.Features.Subjects.CreateSubject;
using TutorHub.Application.Features.Subjects.DeleteSubject;
using TutorHub.Application.Features.Subjects.RestoreSubject;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// PostgreSQL-backed integration tests verifying case-insensitive functional partial unique indexes
/// (UX_Categories_ActiveName, UX_Subjects_ActiveName), global query filters, restore conflicts,
/// and pre-restore AuditLog preservation.
/// </summary>
public class CatalogSoftDeleteAndUniqueIndexTests : IntegrationTestBase
{
    public CatalogSoftDeleteAndUniqueIndexTests(IntegrationWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task CategoryUniqueIndex_RejectsCaseInsensitiveDuplicateActiveName_AndAllowsReuseAfterSoftDelete()
    {
        var (_, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        SetCurrentUser(admin.Id, UserRole.Admin);

        var created = await SendAsync(new CreateCategoryCommand("Toán Học", "Danh mục Toán"));

        // Handler rejects case-insensitive duplicate active category
        var duplicateCreate = () => SendAsync(new CreateCategoryCommand("toán học", null));
        await duplicateCreate.Should().ThrowAsync<ConflictException>();

        // PostgreSQL functional partial unique index UX_Categories_ActiveName also rejects direct DB insert
        Db.Categories.Add(new Category { Id = Guid.NewGuid(), Name = "TOÁN HỌC", IsActive = true });
        var dbInsert = () => Db.SaveChangesAsync();
        var ex = await dbInsert.Should().ThrowAsync<DbUpdateException>();
        ex.Which.InnerException.Should().BeOfType<PostgresException>()
            .Which.Should().Match<PostgresException>(p =>
                p.SqlState == PostgresErrorCodes.UniqueViolation &&
                string.Equals(p.ConstraintName, DbUpdateExceptionExtensions.CategoriesActiveNameIndex, StringComparison.OrdinalIgnoreCase));
        Db.ChangeTracker.Clear();

        // Soft-delete hides category via Global Query Filter and frees the case-insensitive name
        await SendAsync(new DeleteCategoryCommand(created.Id));
        (await Db.Categories.FirstOrDefaultAsync(c => c.Id == created.Id)).Should().BeNull();
        var deletedRow = await Db.Categories.IgnoreQueryFilters().SingleAsync(c => c.Id == created.Id);
        deletedRow.IsDeleted.Should().BeTrue();
        deletedRow.IsActive.Should().BeFalse();

        // New active category with different casing succeeds
        var replacement = await SendAsync(new CreateCategoryCommand("toán học", "Mới"));
        replacement.Id.Should().NotBe(created.Id);

        // Restoring the soft-deleted category conflicts with the new active case-insensitive twin
        var restoreConflict = () => SendAsync(new RestoreCategoryCommand(created.Id));
        await restoreConflict.Should().ThrowAsync<ConflictException>();
    }

    [Fact]
    public async Task SubjectUniqueIndex_IsCaseInsensitivePerCategory_AndRestorePreservesAuditSnapshot()
    {
        var (_, _, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        SetCurrentUser(admin.Id, UserRole.Admin);

        var catA = await SendAsync(new CreateCategoryCommand("Khoa Học Tự Nhiên", null));
        var catB = await SendAsync(new CreateCategoryCommand("Luyện Thi Đại Học", null));

        var subjectA = await SendAsync(new CreateSubjectCommand("Đại Số 12", catA.Id));

        // Same case-insensitive name in the same category is blocked by UX_Subjects_ActiveName
        Db.Subjects.Add(new Subject { Id = Guid.NewGuid(), Name = "đại số 12", CategoryId = catA.Id, IsActive = true });
        var dbInsert = () => Db.SaveChangesAsync();
        var ex = await dbInsert.Should().ThrowAsync<DbUpdateException>();
        ex.Which.InnerException.Should().BeOfType<PostgresException>()
            .Which.Should().Match<PostgresException>(p =>
                p.SqlState == PostgresErrorCodes.UniqueViolation &&
                string.Equals(p.ConstraintName, DbUpdateExceptionExtensions.SubjectsActiveNameIndex, StringComparison.OrdinalIgnoreCase));
        Db.ChangeTracker.Clear();

        // Same name in a different category is permitted
        var subjectB = await SendAsync(new CreateSubjectCommand("đại số 12", catB.Id));
        subjectB.Id.Should().NotBe(subjectA.Id);

        // Soft-delete then restore without conflict — verify AuditLog recorded non-null DeletedAt and DeletedByUserId
        await SendAsync(new DeleteSubjectCommand(subjectA.Id));
        var deletedSnapshot = await Db.Subjects.AsNoTracking().IgnoreQueryFilters().SingleAsync(s => s.Id == subjectA.Id);
        deletedSnapshot.DeletedAt.Should().NotBeNull();
        deletedSnapshot.DeletedByUserId.Should().Be(admin.Id);

        await SendAsync(new RestoreSubjectCommand(subjectA.Id));

        var restoreAudit = await Db.AuditLogs.AsNoTracking()
            .Where(a => a.Action == "SUBJECT_RESTORED" && a.EntityId == subjectA.Id.ToString())
            .SingleAsync();
        restoreAudit.OldValuesJson.Should().Contain("\"deletedAt\"");
        restoreAudit.OldValuesJson.Should().NotContain("\"deletedAt\":null");
        restoreAudit.OldValuesJson.Should().Contain(admin.Id.ToString());
    }
}
