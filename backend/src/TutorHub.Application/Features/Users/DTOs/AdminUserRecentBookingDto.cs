using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Users.DTOs;

public record AdminUserRecentBookingDto(
    Guid Id,
    string SubjectName,
    string OtherPartyName,
    BookingStatus Status,
    decimal TotalPrice,
    int TotalSessions,
    DateTime CreatedAt
);
