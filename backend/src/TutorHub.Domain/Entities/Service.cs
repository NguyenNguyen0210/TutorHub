using TutorHub.Domain.Enums;

namespace TutorHub.Domain.Entities;

public class Service
{
    public Guid Id { get; set; }

    // Relationships
    public Guid TutorProfileId { get; set; }
    public TutorProfile TutorProfile { get; set; } = default!;

    public Guid SubjectId { get; set; }
    public Subject Subject { get; set; } = default!;

    public ICollection<WishlistItem> WishlistItems { get; set; } = new List<WishlistItem>();

    // Content & Scope
    public string Title { get; set; } = default!;
    public string Description { get; set; } = default!;
    public string? ShortDescription { get; set; }
    public string? TagsJson { get; set; }
    public string? LearningScope { get; set; }
    public string? ExpectedOutcome { get; set; }

    // Package specification
    public int TotalSessions { get; set; }
    public int SessionDurationMinutes { get; set; }
    public decimal Price { get; set; }

    // Trial Lesson & Media preview
    /// <summary>
    /// Legacy external trial-lesson link (YouTube/Vimeo/MP4 URL). Kept for
    /// packages published before demo videos were uploaded to our storage.
    /// </summary>
    public string? TrialLessonUrl { get; set; }

    /// <summary>
    /// Public playback URL of the uploaded MP4 demo video
    /// (points at /api/v1/media/{id}/demo-video).
    /// </summary>
    public string? TrialVideoUrl { get; set; }

    public string? CoverImageUrl { get; set; }

    // Extended Course Details (JSONB-backed)
    public string? CurriculumJson { get; set; }
    public string? TargetAudienceJson { get; set; }
    public string? PrerequisitesJson { get; set; }
    public string? FaqsJson { get; set; }

    // Lifecycle
    public ServiceStatus Status { get; private set; } = ServiceStatus.Draft;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }

    // Soft delete columns
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedByUserId { get; set; }

    // Domain state transitions (state machine only — authorization is in Application layer)
    public void Publish()
    {
        if (Status == ServiceStatus.Published)
        {
            throw new InvalidOperationException("Service is already published.");
        }

        if (Status == ServiceStatus.Paused)
        {
            throw new InvalidOperationException("A paused service must be resumed, not republished.");
        }

        if (Status == ServiceStatus.SuspendedByAdmin)
        {
            throw new InvalidOperationException("Service was suspended by an administrator and cannot be published until unsuspended.");
        }

        if (Status is not (ServiceStatus.Draft or ServiceStatus.Unpublished))
        {
            throw new InvalidOperationException($"Service cannot be published from status {Status}.");
        }

        Status = ServiceStatus.Published;
        UpdatedAt = DateTime.UtcNow;
    }

    public void Unpublish()
    {
        if (Status == ServiceStatus.Draft)
        {
            throw new InvalidOperationException("Draft service cannot be unpublished.");
        }

        if (Status == ServiceStatus.Unpublished)
        {
            throw new InvalidOperationException("Service is already unpublished.");
        }

        if (Status == ServiceStatus.SuspendedByAdmin)
        {
            throw new InvalidOperationException("Service is suspended by an administrator and cannot be unpublished by the tutor.");
        }

        if (Status is not (ServiceStatus.Published or ServiceStatus.Paused))
        {
            throw new InvalidOperationException($"Service cannot be unpublished from status {Status}.");
        }

        Status = ServiceStatus.Unpublished;
        UpdatedAt = DateTime.UtcNow;
    }

    public void SuspendByAdmin()
    {
        if (Status == ServiceStatus.SuspendedByAdmin)
        {
            throw new InvalidOperationException("Service is already suspended by an administrator.");
        }

        if (Status is not (ServiceStatus.Published or ServiceStatus.Paused))
        {
            throw new InvalidOperationException($"Only a published or paused service can be suspended by an administrator. Current status: {Status}.");
        }

        Status = ServiceStatus.SuspendedByAdmin;
        UpdatedAt = DateTime.UtcNow;
    }

    public void UnsuspendByAdmin()
    {
        if (Status != ServiceStatus.SuspendedByAdmin)
        {
            throw new InvalidOperationException($"Only a service suspended by an administrator can be unsuspended. Current status: {Status}.");
        }

        Status = ServiceStatus.Unpublished;
        UpdatedAt = DateTime.UtcNow;
    }

    public void Pause()
    {
        if (Status != ServiceStatus.Published)
        {
            throw new InvalidOperationException($"Only a published service can be paused. Current status: {Status}.");
        }

        Status = ServiceStatus.Paused;
        UpdatedAt = DateTime.UtcNow;
    }

    public void Resume()
    {
        if (Status != ServiceStatus.Paused)
        {
            throw new InvalidOperationException($"Only a paused service can be resumed. Current status: {Status}.");
        }

        Status = ServiceStatus.Published;
        UpdatedAt = DateTime.UtcNow;
    }

    public void SoftDelete(Guid? deletedByUserId, DateTime now)
    {
        if (IsDeleted) return;
        IsDeleted = true;
        DeletedAt = now;
        DeletedByUserId = deletedByUserId;
        if (Status != ServiceStatus.SuspendedByAdmin)
        {
            Status = ServiceStatus.Unpublished;
        }
        UpdatedAt = now;
    }

    public void Restore(DateTime now)
    {
        if (!IsDeleted) return;
        IsDeleted = false;
        DeletedAt = null;
        DeletedByUserId = null;
        UpdatedAt = now;
    }
}
