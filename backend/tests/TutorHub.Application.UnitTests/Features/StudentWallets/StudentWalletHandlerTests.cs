using FluentAssertions;
using Moq;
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
using TutorHub.Application.Features.StudentWallets.GetMyTopUpRequests;
using TutorHub.Application.UnitTests.TestHelpers;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.StudentWallets;

public class StudentWalletHandlerTests
{
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly StubCurrentUserService _currentUser = new();
    private readonly StubClock _clock = new(new DateTime(2026, 9, 22, 10, 0, 0, DateTimeKind.Utc));

    [Fact]
    public async Task GetMyTopUpRequests_ReturnsPagedResult_WhenRequestsExist()
    {
        var studentUserId = Guid.NewGuid();
        var studentProfile = new StudentProfile
        {
            Id = Guid.NewGuid(),
            UserId = studentUserId
        };
        var wallet = new StudentWallet
        {
            Id = Guid.NewGuid(),
            StudentProfileId = studentProfile.Id
        };
        var topUp = new TopUpRequest
        {
            Id = Guid.NewGuid(),
            StudentWalletId = wallet.Id,
            Amount = 200_000m,
            TransferReference = "TUTORHUB NAP 11223344 AABB",
            RequestedAt = _clock.UtcNow
        };

        _contextMock.Setup(c => c.StudentProfiles)
            .Returns(MockDbSetHelper.CreateMockDbSet(new List<StudentProfile> { studentProfile }).Object);
        _contextMock.Setup(c => c.Wallets)
            .Returns(MockDbSetHelper.CreateMockDbSet(new List<Wallet> { wallet }).Object);
        _contextMock.Setup(c => c.TopUpRequests)
            .Returns(MockDbSetHelper.CreateMockDbSet(new List<TopUpRequest> { topUp }).Object);

        _currentUser.Set(studentUserId, UserRole.Student);

        var handler = new GetMyTopUpRequestsQueryHandler(_contextMock.Object, _currentUser);
        var result = await handler.Handle(new GetMyTopUpRequestsQuery(1, 20), CancellationToken.None);

        result.Should().NotBeNull();
        result.TotalCount.Should().Be(1);
        result.Items.First().TransferReference.Should().Be("TUTORHUB NAP 11223344 AABB");
    }
}
