using MediatR;
using TutorHub.Application.Features.Bookings.DTOs;

namespace TutorHub.Application.Features.Sessions.AdminUnblockSessionPayout;

public record AdminUnblockSessionPayoutCommand(
    Guid SessionId,
    string Reason
) : IRequest<SessionDto>;

public record AdminUnblockSessionPayoutRequest(string Reason);
