namespace TutorHub.Application.Common.Notifications;

public sealed record StudentTopUpConfirmedNotice(
    Guid TopUpRequestId,
    Guid StudentProfileId,
    Guid StudentUserId,
    MoneyDto Amount,
    Guid AdminId) : Notice(NotificationTypes.StudentTopUpConfirmed);

public sealed record StudentTopUpRejectedNotice(
    Guid TopUpRequestId,
    Guid StudentProfileId,
    Guid StudentUserId,
    string Reason,
    Guid AdminId) : Notice(NotificationTypes.StudentTopUpRejected);

public sealed record StudentWithdrawalCompletedNotice(
    Guid WithdrawalId,
    Guid StudentProfileId,
    Guid StudentUserId,
    MoneyDto Amount,
    Guid AdminId) : Notice(NotificationTypes.StudentWithdrawalCompleted);

public sealed record StudentWithdrawalFailedNotice(
    Guid WithdrawalId,
    Guid StudentProfileId,
    Guid StudentUserId,
    MoneyDto Amount,
    string Reason,
    Guid AdminId) : Notice(NotificationTypes.StudentWithdrawalFailed);
