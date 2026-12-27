using MediatR;
using TutorHub.Application.Features.Bookings.DTOs;

namespace TutorHub.Application.Features.Sessions.ScheduleSessionsBatch;

public record ScheduleSessionsBatchCommand(List<SessionScheduleItem> Items) : IRequest<IReadOnlyList<SessionDto>>;
