using TutorHub.Domain.Entities;

namespace TutorHub.Application.Abstractions.Authentication;

public interface IJwtService
{
    string GenerateAccessToken(User user, Guid? tutorProfileId = null, Guid? studentProfileId = null);
    string GenerateRefreshToken();
}
