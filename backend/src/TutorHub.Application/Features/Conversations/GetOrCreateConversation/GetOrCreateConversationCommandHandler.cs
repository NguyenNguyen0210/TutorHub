using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Features.Conversations.DTOs;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Conversations.GetOrCreateConversation;

public class GetOrCreateConversationCommandHandler : IRequestHandler<GetOrCreateConversationCommand, ConversationDto>
{
    private readonly IAppDbContext _dbContext;
    private readonly IClock _clock;
    private readonly ICurrentUserService _currentUserService;

    public GetOrCreateConversationCommandHandler(
        IAppDbContext dbContext, IClock clock,
        ICurrentUserService currentUserService)
    {
        _dbContext = dbContext;
        _clock = clock;
        _currentUserService = currentUserService;
    }

    public async Task<ConversationDto> Handle(GetOrCreateConversationCommand request, CancellationToken cancellationToken)
    {
        if (!_currentUserService.IsAuthenticated || !_currentUserService.UserId.HasValue)
        {
            throw new UnauthorizedException("User is not authenticated.");
        }

        var currentUserId = _currentUserService.UserId.Value;
        if (currentUserId == request.TargetUserId)
        {
            throw new BadRequestException("Cannot create a conversation with yourself.");
        }

        var currentUser = await _dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == currentUserId)
            .Select(u => new
            {
                u.Id,
                u.Role,
                u.Status,
                u.FullName,
                u.AvatarUrl,
                StudentProfileId = u.StudentProfile != null ? (Guid?)u.StudentProfile.Id : null,
                TutorProfileId = u.TutorProfile != null ? (Guid?)u.TutorProfile.Id : null
            })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new UnauthorizedException("User record not found.");

        var targetUser = await _dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == request.TargetUserId)
            .Select(u => new
            {
                u.Id,
                u.Role,
                u.Status,
                u.FullName,
                u.AvatarUrl,
                StudentProfileId = u.StudentProfile != null ? (Guid?)u.StudentProfile.Id : null,
                TutorProfileId = u.TutorProfile != null ? (Guid?)u.TutorProfile.Id : null
            })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException($"Target user with ID '{request.TargetUserId}' not found.");

        // Canonicalize roles: exactly 1 student profile and 1 tutor profile.
        Guid studentProfileId;
        Guid tutorProfileId;
        bool currentIsStudent;

        if (currentUser.Role == UserRole.Student && targetUser.Role == UserRole.Tutor)
        {
            if (!currentUser.StudentProfileId.HasValue)
                throw new BadRequestException("Current user student profile is missing.");
            if (!targetUser.TutorProfileId.HasValue)
                throw new BadRequestException("Target tutor profile is missing.");

            studentProfileId = currentUser.StudentProfileId.Value;
            tutorProfileId = targetUser.TutorProfileId.Value;
            currentIsStudent = true;
        }
        else if (currentUser.Role == UserRole.Tutor && targetUser.Role == UserRole.Student)
        {
            if (!currentUser.TutorProfileId.HasValue)
                throw new BadRequestException("Current user tutor profile is missing.");
            if (!targetUser.StudentProfileId.HasValue)
                throw new BadRequestException("Target student profile is missing.");

            studentProfileId = targetUser.StudentProfileId.Value;
            tutorProfileId = currentUser.TutorProfileId.Value;
            currentIsStudent = false;
        }
        else if (currentUser.StudentProfileId.HasValue && targetUser.TutorProfileId.HasValue)
        {
            studentProfileId = currentUser.StudentProfileId.Value;
            tutorProfileId = targetUser.TutorProfileId.Value;
            currentIsStudent = true;
        }
        else if (currentUser.TutorProfileId.HasValue && targetUser.StudentProfileId.HasValue)
        {
            studentProfileId = targetUser.StudentProfileId.Value;
            tutorProfileId = currentUser.TutorProfileId.Value;
            currentIsStudent = false;
        }
        else
        {
            throw new BadRequestException("A conversation can only be created between a student and a tutor.");
        }

        // Return existing conversation with latest message & unread count derived from Messages.
        var existing = await LoadExistingConversationAsync(studentProfileId, tutorProfileId, currentUserId, cancellationToken);
        if (existing != null)
        {
            return existing;
        }

        if (currentUser.Status != AccountStatus.Active)
        {
            throw new ForbiddenException("Your account must be active to start a new conversation.");
        }

        if (targetUser.Status != AccountStatus.Active)
        {
            throw new BadRequestException("Cannot start a new conversation with an inactive user.");
        }

        var newConversation = new Conversation
        {
            Id = Guid.NewGuid(),
            StudentProfileId = studentProfileId,
            TutorProfileId = tutorProfileId,
            CreatedAt = _clock.UtcNow
        };

        _dbContext.Conversations.Add(newConversation);

        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(DbUpdateExceptionExtensions.ConversationsParticipantsIndex))
        {
            // Race condition: another request created the same participant pair concurrently.
            _dbContext.Conversations.Entry(newConversation).State = EntityState.Detached;
            return await LoadExistingConversationAsync(studentProfileId, tutorProfileId, currentUserId, cancellationToken)
                ?? throw new NotFoundException("Conversation", studentProfileId);
        }

        var studentUser = currentIsStudent ? currentUser : targetUser;
        var tutorUser = currentIsStudent ? targetUser : currentUser;

        return new ConversationDto
        {
            Id = newConversation.Id,
            StudentProfileId = studentProfileId,
            StudentUserId = studentUser.Id,
            StudentName = studentUser.FullName ?? string.Empty,
            StudentAvatarUrl = studentUser.AvatarUrl,
            TutorProfileId = tutorProfileId,
            TutorUserId = tutorUser.Id,
            TutorName = tutorUser.FullName ?? string.Empty,
            TutorAvatarUrl = tutorUser.AvatarUrl,
            CreatedAt = newConversation.CreatedAt,
            LastMessageId = null,
            LastMessageAt = null,
            LastMessagePreview = null,
            UnreadCount = 0
        };
    }

    private async Task<ConversationDto?> LoadExistingConversationAsync(
        Guid studentProfileId,
        Guid tutorProfileId,
        Guid currentUserId,
        CancellationToken cancellationToken)
    {
        var row = await _dbContext.Conversations
            .AsNoTracking()
            .Where(c => c.StudentProfileId == studentProfileId && c.TutorProfileId == tutorProfileId)
            .Select(c => new
            {
                c.Id,
                c.StudentProfileId,
                StudentUserId = c.StudentProfile != null ? c.StudentProfile.UserId : Guid.Empty,
                StudentName = c.StudentProfile != null && c.StudentProfile.User != null ? c.StudentProfile.User.FullName : string.Empty,
                StudentAvatarUrl = c.StudentProfile != null && c.StudentProfile.User != null ? c.StudentProfile.User.AvatarUrl : null,
                c.TutorProfileId,
                TutorUserId = c.TutorProfile != null ? c.TutorProfile.UserId : Guid.Empty,
                TutorName = c.TutorProfile != null && c.TutorProfile.User != null ? c.TutorProfile.User.FullName : string.Empty,
                TutorAvatarUrl = c.TutorProfile != null && c.TutorProfile.User != null ? c.TutorProfile.User.AvatarUrl : null,
                c.CreatedAt,
                UnreadCount = _dbContext.Messages.Count(m =>
                    m.ConversationId == c.Id && m.SenderUserId != currentUserId && !m.IsRead)
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (row == null)
        {
            return null;
        }

        var lastMessage = await _dbContext.Messages
            .AsNoTracking()
            .Where(m => m.ConversationId == row.Id)
            .OrderByDescending(m => m.CreatedAt)
            .ThenByDescending(m => m.Id)
            .Select(m => new
            {
                m.Id,
                m.CreatedAt,
                Content = m.Content.Length > 100 ? m.Content.Substring(0, 100) : m.Content
            })
            .FirstOrDefaultAsync(cancellationToken);

        return new ConversationDto
        {
            Id = row.Id,
            StudentProfileId = row.StudentProfileId,
            StudentUserId = row.StudentUserId,
            StudentName = row.StudentName,
            StudentAvatarUrl = row.StudentAvatarUrl,
            TutorProfileId = row.TutorProfileId,
            TutorUserId = row.TutorUserId,
            TutorName = row.TutorName,
            TutorAvatarUrl = row.TutorAvatarUrl,
            CreatedAt = row.CreatedAt,
            LastMessageId = lastMessage?.Id,
            LastMessageAt = lastMessage?.CreatedAt,
            LastMessagePreview = lastMessage != null
                ? ConversationDto.FormatPreview(lastMessage.Content)
                : null,
            UnreadCount = row.UnreadCount
        };
    }
}
