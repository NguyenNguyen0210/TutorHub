namespace TutorHub.Api.Contracts.Payments;

public record InitiatePaymentRequest(
    Guid BookingId
);
