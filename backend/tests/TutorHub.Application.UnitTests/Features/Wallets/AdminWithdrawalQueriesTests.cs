using FluentAssertions;
using Moq;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Wallets.GetAdminWithdrawalById;
using TutorHub.Application.Features.Wallets.GetAdminWithdrawals;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.UnitTests.Features.Wallets;

public class AdminWithdrawalQueriesTests
{
    private static (Mock<IAppDbContext> Context, Withdrawal TutorPending, Withdrawal TutorProcessing, Withdrawal StudentPending) SeedContext()
    {
        var now = new DateTime(2026, 12, 30, 8, 0, 0, DateTimeKind.Utc);
        var adminId = Guid.NewGuid();
        var admin = new User { Id = adminId, FullName = "Admin One", Email = "admin@test.local", Role = UserRole.Admin };

        var tutorUser = new User { Id = Guid.NewGuid(), FullName = "Tutor Alice", Email = "tutor@test.local", Role = UserRole.Tutor, AvatarUrl = "https://cdn.test/tutor.png" };
        var tutorProfile = new TutorProfile { Id = Guid.NewGuid(), UserId = tutorUser.Id, User = tutorUser };
        var tutorWallet = new Wallet { Id = Guid.NewGuid(), UserId = tutorUser.Id, User = tutorUser, TutorProfileId = tutorProfile.Id, TutorProfile = tutorProfile };

        var studentUser = new User { Id = Guid.NewGuid(), FullName = "Student Bob", Email = "student@test.local", Role = UserRole.Student, AvatarUrl = "https://cdn.test/student.png" };
        var studentProfile = new StudentProfile { Id = Guid.NewGuid(), UserId = studentUser.Id, User = studentUser };
        var studentWallet = new Wallet { Id = Guid.NewGuid(), UserId = studentUser.Id, User = studentUser, StudentProfileId = studentProfile.Id, StudentProfile = studentProfile };

        var tutorPending = new Withdrawal
        {
            Id = Guid.NewGuid(),
            WalletId = tutorWallet.Id,
            Wallet = tutorWallet,
            Amount = 200_000m,
            BankName = "Vietcombank",
            AccountNumber = "1111111111",
            AccountHolderName = "TUTOR ALICE",
            RequestedAt = now.AddMinutes(-30)
        };

        var tutorProcessing = new Withdrawal
        {
            Id = Guid.NewGuid(),
            WalletId = tutorWallet.Id,
            Wallet = tutorWallet,
            Amount = 300_000m,
            BankName = "Techcombank",
            AccountNumber = "2222222222",
            AccountHolderName = "TUTOR ALICE",
            RequestedAt = now.AddMinutes(-20)
        };
        tutorProcessing.MarkProcessing(adminId, now.AddMinutes(-15));
        tutorProcessing.ProcessingStartedByAdmin = admin;

        var studentPending = new Withdrawal
        {
            Id = Guid.NewGuid(),
            WalletId = studentWallet.Id,
            Wallet = studentWallet,
            Amount = 150_000m,
            BankName = "MB Bank",
            AccountNumber = "3333333333",
            AccountHolderName = "STUDENT BOB",
            RequestedAt = now.AddMinutes(-10)
        };

        var context = new Mock<IAppDbContext>();
        context.Setup(c => c.Withdrawals).Returns(MockDbSetHelper.CreateMockDbSet(new List<Withdrawal>
        {
            tutorPending,
            tutorProcessing,
            studentPending
        }).Object);

        context.Setup(c => c.WalletTransactions).Returns(MockDbSetHelper.CreateMockDbSet(new List<WalletTransaction>
        {
            new()
            {
                Id = Guid.NewGuid(),
                WalletId = studentWallet.Id,
                WithdrawalId = studentPending.Id,
                Type = WalletTransactionType.WithdrawalDebit,
                Direction = FinancialDirection.Debit,
                Amount = 150_000m,
                BalanceBefore = 500_000m,
                BalanceAfter = 350_000m,
                CreatedAt = now.AddMinutes(-10)
            }
        }).Object);

        context.Setup(c => c.AuditLogs).Returns(MockDbSetHelper.CreateMockDbSet(new List<AuditLog>
        {
            new()
            {
                Id = Guid.NewGuid(),
                EntityName = "Withdrawal",
                EntityId = studentPending.Id.ToString(),
                Action = "WithdrawalCompleted",
                NewValuesJson = """{"bankTransferReference":"FT-STUDENT-01","reconciliationNote":"Matched"}""",
                CreatedAt = now
            }
        }).Object);

        return (context, tutorPending, tutorProcessing, studentPending);
    }

    [Fact]
    public async Task GetAdminWithdrawals_FiltersByRoleStatusAndRecordId_AndProjectsOwnerMetadata()
    {
        var (context, tutorPending, tutorProcessing, studentPending) = SeedContext();
        var handler = new GetAdminWithdrawalsQueryHandler(context.Object);

        var all = await handler.Handle(new GetAdminWithdrawalsQuery(PageSize: 100), CancellationToken.None);
        all.TotalCount.Should().Be(3);
        all.Items.Select(x => x.Id).Should().Equal(studentPending.Id, tutorProcessing.Id, tutorPending.Id);

        var tutors = await handler.Handle(new GetAdminWithdrawalsQuery(Role: UserRole.Tutor), CancellationToken.None);
        tutors.TotalCount.Should().Be(2);
        tutors.Items.Should().OnlyContain(x => x.OwnerRole == UserRole.Tutor && x.TutorProfileId != null);

        var students = await handler.Handle(new GetAdminWithdrawalsQuery(Role: UserRole.Student), CancellationToken.None);
        students.Items.Should().ContainSingle();
        var studentDto = students.Items.Single();
        studentDto.Id.Should().Be(studentPending.Id);
        studentDto.OwnerRole.Should().Be(UserRole.Student);
        studentDto.StudentProfileId.Should().NotBeNull();
        studentDto.StudentName.Should().Be("Student Bob");
        studentDto.StudentEmail.Should().Be("student@test.local");
        studentDto.TutorAvatarUrl.Should().Be("https://cdn.test/student.png");

        var byRecord = await handler.Handle(new GetAdminWithdrawalsQuery(Role: UserRole.Student, RecordId: studentPending.Id), CancellationToken.None);
        byRecord.Items.Should().ContainSingle(x => x.Id == studentPending.Id);

        var tutorProcessingOnly = await handler.Handle(new GetAdminWithdrawalsQuery(Status: WithdrawalStatus.Processing, Role: UserRole.Tutor), CancellationToken.None);
        tutorProcessingOnly.Items.Should().ContainSingle(x => x.Id == tutorProcessing.Id);
    }

    [Fact]
    public async Task GetAdminWithdrawalSummary_SupportsOptionalRoleScope()
    {
        var (context, _, _, _) = SeedContext();
        var handler = new GetAdminWithdrawalSummaryQueryHandler(context.Object);

        var all = await handler.Handle(new GetAdminWithdrawalSummaryQuery(), CancellationToken.None);
        all.Should().Be(new AdminWithdrawalSummaryDto(PendingCount: 2, ProcessingCount: 1, TotalCount: 3));

        var tutor = await handler.Handle(new GetAdminWithdrawalSummaryQuery(UserRole.Tutor), CancellationToken.None);
        tutor.Should().Be(new AdminWithdrawalSummaryDto(PendingCount: 1, ProcessingCount: 1, TotalCount: 2));

        var student = await handler.Handle(new GetAdminWithdrawalSummaryQuery(UserRole.Student), CancellationToken.None);
        student.Should().Be(new AdminWithdrawalSummaryDto(PendingCount: 1, ProcessingCount: 0, TotalCount: 1));
    }

    [Fact]
    public async Task GetAdminWithdrawalById_ResolvesBothTutorAndStudentWithdrawals()
    {
        var (context, tutorPending, _, studentPending) = SeedContext();
        var handler = new GetAdminWithdrawalByIdQueryHandler(context.Object);

        var studentDetail = await handler.Handle(new GetAdminWithdrawalByIdQuery(studentPending.Id), CancellationToken.None);
        studentDetail.OwnerRole.Should().Be(UserRole.Student);
        studentDetail.StudentProfileId.Should().NotBeNull();
        studentDetail.AvailableBalanceAtRequest.Should().Be(500_000m);
        studentDetail.AvailableBalanceAfterReservation.Should().Be(350_000m);
        studentDetail.BankTransferReference.Should().Be("FT-STUDENT-01");
        studentDetail.ReconciliationNote.Should().Be("Matched");

        var tutorDetail = await handler.Handle(new GetAdminWithdrawalByIdQuery(tutorPending.Id), CancellationToken.None);
        tutorDetail.OwnerRole.Should().Be(UserRole.Tutor);
        tutorDetail.TutorProfileId.Should().NotBeNull();

        var missing = () => handler.Handle(new GetAdminWithdrawalByIdQuery(Guid.NewGuid()), CancellationToken.None);
        await missing.Should().ThrowAsync<NotFoundException>();
    }
}
