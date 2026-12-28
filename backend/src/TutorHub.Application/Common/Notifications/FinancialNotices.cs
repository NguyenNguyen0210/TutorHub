using TutorHub.Domain.Enums;

namespace TutorHub.Application.Common.Notifications;

public sealed record EarningCreatedNotice(
    Guid SessionId,
    Guid TutorProfileId,
    Guid TutorUserId,
    MoneyDto Gross,
    MoneyDto Fee,
    MoneyDto NetPayout,
    Guid TransactionId) : Notice(NotificationTypes.EarningCreated)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) => SessionLink(role, SessionId);
}

public sealed record RefundCreatedNotice(
    Guid EnrollmentId,
    Guid StudentUserId,
    MoneyDto Amount,
    Guid TransactionId) : Notice(NotificationTypes.RefundCreated)
{
    public Guid? BookingId { get; init; }

    public override string ResolveDeepLink(UserRole role, Guid recipientId) => RefundLink(role, EnrollmentId, BookingId);
}

public sealed record RefundCompletedNotice(
    Guid EnrollmentId,
    Guid StudentUserId,
    MoneyDto Amount,
    Guid TransactionId) : Notice(NotificationTypes.RefundCompleted)
{
    public Guid? BookingId { get; init; }

    public override string ResolveDeepLink(UserRole role, Guid recipientId) => RefundLink(role, EnrollmentId, BookingId);
}

public sealed record RefundFailedNotice(
    Guid EnrollmentId,
    Guid StudentUserId,
    MoneyDto Amount,
    Guid TransactionId,
    string Reason) : Notice(NotificationTypes.RefundFailed)
{
    public Guid? BookingId { get; init; }

    public override string ResolveDeepLink(UserRole role, Guid recipientId) => RefundLink(role, EnrollmentId, BookingId);
}

public sealed record WithdrawalRequestedNotice(
    Guid WithdrawalId,
    Guid TutorProfileId,
    Guid TutorUserId,
    MoneyDto Amount) : Notice(NotificationTypes.WithdrawalRequested)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) => WithdrawalLink(role, WithdrawalId);
}

public sealed record WithdrawalCompletedNotice(
    Guid WithdrawalId,
    Guid TutorProfileId,
    Guid TutorUserId,
    MoneyDto Amount) : Notice(NotificationTypes.WithdrawalCompleted)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) => WithdrawalLink(role, WithdrawalId);
}

public sealed record WithdrawalFailedNotice(
    Guid WithdrawalId,
    Guid TutorProfileId,
    Guid TutorUserId,
    MoneyDto Amount,
    string Reason) : Notice(NotificationTypes.WithdrawalFailed)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) => WithdrawalLink(role, WithdrawalId);
}
