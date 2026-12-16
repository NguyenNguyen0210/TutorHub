using MediatR;

namespace TutorHub.Application.Features.Payments.PayBookingFromWallet;

public record PayBookingFromWalletCommand(Guid BookingId) : IRequest<PayBookingFromWalletResultDto>;
