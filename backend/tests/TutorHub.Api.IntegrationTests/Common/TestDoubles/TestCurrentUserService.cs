using Microsoft.AspNetCore.Http;
using TutorHub.Api.Authentication;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.IntegrationTests;

/// <summary>
/// Ambient or per-scope current-user for integration tests.
/// </summary>
public sealed class TestCurrentUserService : ICurrentUserService
{
    public bool IsExplicitlySet { get; private set; }
    public Guid? UserId { get; private set; } = Guid.NewGuid();
    public string? Email { get; private set; } = "integration@tutorhub.local";
    public UserRole? Role { get; private set; } = UserRole.Admin;
    public Guid? TutorProfileId { get; private set; }
    public Guid? StudentProfileId { get; private set; }
    public bool IsAuthenticated { get; private set; } = true;

    public void Set(
        Guid? userId,
        UserRole? role = null,
        bool isAuthenticated = true,
        Guid? tutorProfileId = null,
        Guid? studentProfileId = null)
    {
        IsExplicitlySet = true;
        UserId = userId;
        Role = role;
        IsAuthenticated = isAuthenticated;
        TutorProfileId = tutorProfileId;
        StudentProfileId = studentProfileId;
    }

    public Guid UserIdOrThrow()
    {
        if (!IsAuthenticated || !UserId.HasValue)
        {
            throw new UnauthorizedException("User is not authenticated.");
        }

        return UserId.Value;
    }
}

/// <summary>
/// Scoped ICurrentUserService resolver:
/// 1) Explicit per-scope override (SendAsAsync)
/// 2) Real HTTP JWT claims (CurrentUserService) when an authenticated HttpContext exists
/// 3) Ambient factory CurrentUser set by legacy SetCurrentUser(...)
/// </summary>
public sealed class ScopedTestCurrentUserService : ICurrentUserService
{
    private readonly TestCurrentUserService _scopedOverride;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly CurrentUserService _realHttpUser;
    private readonly TestCurrentUserService _ambientFallback;

    public ScopedTestCurrentUserService(
        TestCurrentUserService scopedOverride,
        IHttpContextAccessor httpContextAccessor,
        TestCurrentUserService ambientFallback)
    {
        _scopedOverride = scopedOverride;
        _httpContextAccessor = httpContextAccessor;
        _realHttpUser = new CurrentUserService(httpContextAccessor);
        _ambientFallback = ambientFallback;
    }

    private ICurrentUserService Active =>
        _scopedOverride.IsExplicitlySet
            ? _scopedOverride
            : _httpContextAccessor.HttpContext?.User?.Identity?.IsAuthenticated == true
                ? _realHttpUser
                : _ambientFallback;

    public Guid? UserId => Active.UserId;
    public string? Email => Active.Email;
    public UserRole? Role => Active.Role;
    public Guid? TutorProfileId => Active.TutorProfileId;
    public Guid? StudentProfileId => Active.StudentProfileId;
    public bool IsAuthenticated => Active.IsAuthenticated;
    public Guid UserIdOrThrow() => Active.UserIdOrThrow();
}
