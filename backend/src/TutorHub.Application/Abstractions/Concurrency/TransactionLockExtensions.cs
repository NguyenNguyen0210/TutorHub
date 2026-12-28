namespace TutorHub.Application.Abstractions.Concurrency;

public static class TransactionLockExtensions
{
    // Lock the aggregate before loading sibling sessions used to calculate progress.
    // Call only after locking the individual session, matching cancellation lock order.
    public static Task LockEnrollmentForSessionAsync(
        this ITransactionLock transactionLock,
        IAppDbContext context,
        Guid sessionId,
        CancellationToken cancellationToken) =>
        transactionLock.LockRowAsync(
            context,
            $"SELECT 1 FROM \"Enrollments\" WHERE \"Id\" = (SELECT \"EnrollmentId\" FROM \"Sessions\" WHERE \"Id\" = {sessionId}) FOR UPDATE",
            cancellationToken);
}
