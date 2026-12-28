using TutorHub.Domain.Enums;

namespace TutorHub.Application.Common.Notifications;

public sealed record StudentTopUpConfirmedNotice(
    Guid TopUpRequestId,
    Guid StudentProfileId,
    Guid StudentUserId,
    MoneyDto Amount,
    Guid AdminId) : Notice(NotificationTypes.StudentTopUpConfirmed)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) =>
        $"/student/wallet?tab=topups&recordId={TopUpRequestId}";
}

public sealed record StudentTopUpRejectedNotice(
    Guid TopUpRequestId,
    Guid StudentProfileId,
    Guid StudentUserId,
    string Reason,
    Guid AdminId) : Notice(NotificationTypes.StudentTopUpRejected)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) =>
        $"/student/wallet?tab=topups&recordId={TopUpRequestId}";
}

public sealed record StudentWithdrawalCompletedNotice(
    Guid WithdrawalId,
    Guid StudentProfileId,
    Guid StudentUserId,
    MoneyDto Amount,
    Guid AdminId) : Notice(NotificationTypes.StudentWithdrawalCompleted)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) =>
        $"/student/wallet?tab=withdrawals&recordId={WithdrawalId}";
}

public sealed record StudentWithdrawalFailedNotice(
    Guid WithdrawalId,
    Guid StudentProfileId,
    Guid StudentUserId,
    MoneyDto Amount,
    string Reason,
    Guid AdminId) : Notice(NotificationTypes.StudentWithdrawalFailed)
{
    public override string ResolveDeepLink(UserRole role, Guid recipientId) =>
        $"/student/wallet?tab=withdrawals&recordId={WithdrawalId}";
}
