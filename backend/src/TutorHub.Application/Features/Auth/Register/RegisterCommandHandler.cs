using TutorHub.Application.Common.Email;
using MediatR;
using Microsoft.EntityFrameworkCore;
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
using TutorHub.Application.Features.Auth.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Auth.Register;

public class RegisterCommandHandler : IRequestHandler<RegisterCommand, RegisterResponseDto>
{
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IPasswordHasher _passwordHasher;
    private readonly TutorHub.Application.Options.EmailOptions _emailOptions;

    public RegisterCommandHandler(
        IAppDbContext context, IClock clock,
        IPasswordHasher passwordHasher,
        Microsoft.Extensions.Options.IOptions<TutorHub.Application.Options.EmailOptions>? emailOptions = null)
    {
        _context = context;
        _clock = clock;
        _passwordHasher = passwordHasher;
        _emailOptions = emailOptions?.Value ?? new TutorHub.Application.Options.EmailOptions { SiteUrl = "http://localhost:5173" };
    }

    public async Task<RegisterResponseDto> Handle(RegisterCommand request, CancellationToken cancellationToken)
    {
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();

        var emailExists = await _context.Users
            .AnyAsync(u => u.Email.ToLower() == normalizedEmail, cancellationToken);

        if (emailExists)
        {
            throw new ConflictException("Email này đã được đăng ký tài khoản. Vui lòng sử dụng email khác hoặc đăng nhập.");
        }

        string? cleanPhone = null;
        if (!string.IsNullOrWhiteSpace(request.Phone))
        {
            cleanPhone = request.Phone.Trim().Replace(" ", "").Replace("-", "").Replace(".", "");
            if (cleanPhone.StartsWith("+84"))
            {
                cleanPhone = "0" + cleanPhone.Substring(3);
            }
            else if (cleanPhone.StartsWith("84") && cleanPhone.Length == 11)
            {
                cleanPhone = "0" + cleanPhone.Substring(2);
            }
        }

        var userId = Guid.NewGuid();
        var user = new User
        {
            Id = userId,
            Email = normalizedEmail,
            PasswordHash = _passwordHasher.HashPassword(request.Password),
            FullName = request.FullName.Trim(),
            Phone = cleanPhone,
            Role = request.Role,
            Status = AccountStatus.Active,
            CreatedAt = _clock.UtcNow
        };

        if (request.Role == UserRole.Student)
        {
            var studentProfileId = Guid.NewGuid();
            var studentProfile = new StudentProfile
            {
                Id = studentProfileId,
                UserId = userId
            };

            user.StudentProfile = studentProfile;
            _context.StudentProfiles.Add(studentProfile);

            var now = _clock.UtcNow;
            _context.Wallets.Add(new Wallet
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                StudentProfileId = studentProfileId,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        _context.Users.Add(user);

        // Dispatched welcome notification + email delivery
        var welcomeNotif = new Notification
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Title = "Chào mừng bạn đến với TutorHub — Đăng ký tài khoản thành công",
            Message = $"Xin chào {user.FullName}! Tài khoản của bạn đã được khởi tạo thành công trên TutorHub với vai trò {user.Role}. Hãy đăng nhập để hoàn tất hồ sơ và trải nghiệm các khóa học chất lượng cao.",
            Type = "Welcome",
            DeepLink = "/auth/login",
            IsCritical = true,
            DeduplicationKey = $"account:welcome:{user.Id}",
            CreatedAt = _clock.UtcNow
        };
        _context.Notifications.Add(welcomeNotif);

        var emailContent = EmailTemplates.Welcome(user.FullName, user.Email, user.Role, _clock.UtcNow, _emailOptions.NormalizedSiteUrl);
        var welcomeEmail = new EmailDelivery
        {
            Id = Guid.NewGuid(),
            NotificationId = welcomeNotif.Id,
            Notification = welcomeNotif,
            UserId = user.Id,
            ToEmail = user.Email,
            Subject = emailContent.Subject,
            Body = emailContent.Html,
            Status = EmailDeliveryStatus.Pending,
            CreatedAt = _clock.UtcNow
        };
        _context.EmailDeliveries.Add(welcomeEmail);

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(
            DbUpdateExceptionExtensions.UsersEmailIndex,
            DbUpdateExceptionExtensions.UsersNormalizedEmailIndex))
        {
            throw new ConflictException("Email này đã được đăng ký tài khoản. Vui lòng sử dụng email khác hoặc đăng nhập.");
        }

        // EmailDeliveryJob delivers the durable welcome email. SMTP must not
        // delay the response after the account has already been committed.

        return new RegisterResponseDto(
            user.Id,
            user.Email,
            user.FullName,
            user.Phone,
            user.Role.ToString(),
            user.Status.ToString()
        );
    }
}
