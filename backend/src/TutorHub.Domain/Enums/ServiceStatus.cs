namespace TutorHub.Domain.Enums;

public enum ServiceStatus
{
    Draft,            // Created by tutor, not yet public
    Published,        // Active and visible on marketplace
    Paused,           // Temporarily hidden by tutor (Tạm dừng); resumable to Published
    Unpublished,      // Hidden by tutor; tutor can publish again
    SuspendedByAdmin  // Suspended by admin for policy violation; only admin can unsuspend
}
