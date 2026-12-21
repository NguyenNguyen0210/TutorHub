namespace TutorHub.Application.Common.Notifications;

public record MoneyDto(
    decimal Amount,
    string Currency = "VND"
);
