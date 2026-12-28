using TutorHub.Application.Features.Sessions.ScheduleSessionsBatch;

namespace TutorHub.Api.Contracts.Sessions;

public record ScheduleSessionsBatchRequest(
    List<SessionScheduleItem> Items
);
