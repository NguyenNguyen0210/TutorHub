namespace TutorHub.Api.Contracts.Sessions;

public record ScheduleSessionRequest(
    DateTime StartAt,
    DateTime EndAt
);
