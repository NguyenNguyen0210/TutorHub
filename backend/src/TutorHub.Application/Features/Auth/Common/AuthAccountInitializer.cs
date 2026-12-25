using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Auth.Common;

/// <summary>
/// Stages a new <see cref="User"/>, its <see cref="StudentProfile"/> and <see cref="Wallet"/>
/// (for <see cref="UserRole.Student"/> only), and the initial welcome <see cref="Notification"/>
/// on <see cref="IAppDbContext"/>. Tutors remain without a profile or wallet until an Admin
/// approves their <see cref="TutorApplication"/>.
/// Callers remain responsible for <c>SaveChangesAsync</c> and sending the welcome email after commit.
/// </summary>
public static class AuthAccountInitializer
{
    public static (User User, Notification WelcomeNotification) StageAccount(
        IAppDbContext context,
        string normalizedEmail,
        string passwordHash,
        string fullName,
        UserRole role,
        DateTime now,
        string? phone = null,
        string? avatarUrl = null)
    {
        var userId = Guid.NewGuid();
        var user = new User
        {
            Id = userId,
            Email = normalizedEmail,
            PasswordHash = passwordHash,
            FullName = fullName,
            Phone = phone,
            AvatarUrl = avatarUrl,
            Role = role,
            Status = AccountStatus.Active,
            CreatedAt = now
        };

        if (role == UserRole.Student)
        {
            var studentProfile = new StudentProfile
            {
                Id = Guid.NewGuid(),
                UserId = userId
            };
            user.StudentProfile = studentProfile;
            context.StudentProfiles.Add(studentProfile);

            context.Wallets.Add(new Wallet
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                StudentProfileId = studentProfile.Id,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        context.Users.Add(user);

        var welcomeNotification = new Notification
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Title = "Chào mừng bạn đến với TutorHub — Đăng ký tài khoản thành công",
            Message = $"Xin chào {user.FullName}! Tài khoản của bạn đã được khởi tạo thành công trên TutorHub với vai trò {user.Role}.",
            Type = "Welcome",
            DeepLink = "/auth/login",
            IsCritical = true,
            DeduplicationKey = $"account:welcome:{user.Id}",
            CreatedAt = now
        };
        context.Notifications.Add(welcomeNotification);

        return (user, welcomeNotification);
    }
}
