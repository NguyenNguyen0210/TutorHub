using FluentAssertions;
using Moq;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Features.Auth.Common;
using TutorHub.Application.Options;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.UnitTests.Common.Builders;

namespace TutorHub.Application.UnitTests.Features.Auth.Common;

public class AuthSessionServiceTests
{
    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly Mock<IJwtService> _jwtServiceMock = new();
    private readonly List<RefreshToken> _refreshTokens = [];
    private readonly AuthSessionService _service;

    public AuthSessionServiceTests()
    {
        _contextMock.Setup(c => c.RefreshTokens).Returns(MockDbSetHelper.CreateMockDbSet(_refreshTokens).Object);
        _jwtServiceMock.Setup(j => j.GenerateAccessToken(It.IsAny<User>(), It.IsAny<Guid?>(), It.IsAny<Guid?>()))
            .Returns("jwt-access-token");
        _jwtServiceMock.Setup(j => j.GenerateRefreshToken())
            .Returns("raw-refresh-token");

        _service = new AuthSessionService(
            _contextMock.Object,
            _jwtServiceMock.Object,
            new StubRefreshTokenHasher(),
            Microsoft.Extensions.Options.Options.Create(new AuthTokenLifetimeOptions
            {
                AccessTokenExpirationMinutes = 15,
                RefreshTokenExpirationDays = 10
            }));
    }

    [Fact]
    public void CreateSession_ForStudent_StagesHashedRefreshToken_MapsStudentProfile_AndDoesNotSave()
    {
        var user = new UserBuilder().WithEmail("student@example.com").WithRole(UserRole.Student).Build();
        var studentProfileId = Guid.NewGuid();
        user.StudentProfile = new StudentProfile { Id = studentProfileId, UserId = user.Id };
        var now = new DateTime(2026, 12, 25, 4, 0, 0, DateTimeKind.Utc);

        var response = _service.CreateSession(user, now);

        response.AccessToken.Should().Be("jwt-access-token");
        response.RefreshToken.Should().Be("raw-refresh-token");
        response.TokenType.Should().Be("Bearer");
        response.ExpiresIn.Should().Be(900);
        response.User.Id.Should().Be(user.Id);
        response.User.Role.Should().Be("Student");
        response.User.IdProfile.Should().Be(studentProfileId);

        _refreshTokens.Should().ContainSingle(t =>
            t.UserId == user.Id &&
            t.TokenHash == "hash:raw-refresh-token" &&
            t.CreatedAt == now &&
            t.ExpiresAt == now.AddDays(10));

        _jwtServiceMock.Verify(j => j.GenerateAccessToken(user, null, studentProfileId), Times.Once);
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void CreateSession_ForTutor_MapsTutorProfileId()
    {
        var user = new UserBuilder().WithEmail("tutor@example.com").WithRole(UserRole.Tutor).Build();
        var tutorProfileId = Guid.NewGuid();
        user.TutorProfile = new TutorProfile { Id = tutorProfileId, UserId = user.Id };
        var now = new DateTime(2026, 12, 25, 4, 0, 0, DateTimeKind.Utc);

        var response = _service.CreateSession(user, now);

        response.User.Role.Should().Be("Tutor");
        response.User.IdProfile.Should().Be(tutorProfileId);
        _jwtServiceMock.Verify(j => j.GenerateAccessToken(user, tutorProfileId, null), Times.Once);
    }

    [Fact]
    public void CreateSession_ForAdmin_MapsNullProfileId()
    {
        var user = new UserBuilder().WithEmail("admin@example.com").WithRole(UserRole.Admin).Build();
        var now = new DateTime(2026, 12, 25, 4, 0, 0, DateTimeKind.Utc);

        var response = _service.CreateSession(user, now);

        response.User.Role.Should().Be("Admin");
        response.User.IdProfile.Should().BeNull();
    }

    [Fact]
    public void IssueTokens_StagesHashedRefreshToken_ReturnsAccessExpiry_AndDoesNotSave()
    {
        var user = new UserBuilder().WithEmail("tutor@example.com").WithRole(UserRole.Tutor).Build();
        var tutorProfileId = Guid.NewGuid();
        user.TutorProfile = new TutorProfile { Id = tutorProfileId, UserId = user.Id };
        var now = new DateTime(2026, 12, 25, 4, 0, 0, DateTimeKind.Utc);

        var response = _service.IssueTokens(user, now);

        response.AccessToken.Should().Be("jwt-access-token");
        response.RefreshToken.Should().Be("raw-refresh-token");
        response.ExpiresAt.Should().Be(now.AddMinutes(15));

        _refreshTokens.Should().ContainSingle(t =>
            t.UserId == user.Id &&
            t.TokenHash == "hash:raw-refresh-token" &&
            t.CreatedAt == now &&
            t.ExpiresAt == now.AddDays(10));

        _jwtServiceMock.Verify(j => j.GenerateAccessToken(user, tutorProfileId, null), Times.Once);
        _contextMock.Verify(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}
