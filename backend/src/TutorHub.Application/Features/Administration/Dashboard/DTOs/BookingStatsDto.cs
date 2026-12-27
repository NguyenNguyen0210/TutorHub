namespace TutorHub.Application.Features.Administration.Dashboard.DTOs;

public record BookingStatsDto(
    int TotalBookings,
    int HoldingBookings,
    int PaidBookings,
    int CancelledBookings,
    int ExpiredBookings
);
