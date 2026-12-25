using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Features.Auth.Common;
using TutorHub.Application.Features.Auth.DTOs;
using TutorHub.Application.Features.Notifications;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Auth.Register;

public class RegisterCommandHandler : IRequestHandler<RegisterCommand, RegisterResponseDto>
{
    private readonly NotificationService _notifications;
    private readonly IAppDbContext _context;
    private readonly IClock _clock;
    private readonly IPasswordHasher _passwordHasher;

    public RegisterCommandHandler(
        NotificationService notifications,
        IAppDbContext context, IClock clock,
        IPasswordHasher passwordHasher)
    {
        _notifications = notifications;
        _context = context;
        _clock = clock;
        _passwordHasher = passwordHasher;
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

        var now = _clock.UtcNow;
        var (user, welcomeNotif) = AuthAccountInitializer.StageAccount(
            _context,
            normalizedEmail,
            passwordHash: _passwordHasher.HashPassword(request.Password),
            fullName: request.FullName.Trim(),
            role: request.Role,
            now: now,
            phone: cleanPhone);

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

        await _notifications.SendAccountEmailAsync(user, welcomeNotif, cancellationToken);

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
