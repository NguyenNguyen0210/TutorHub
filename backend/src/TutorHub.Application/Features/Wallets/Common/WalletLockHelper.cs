using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.Wallets.Common;

/// <summary>
/// Acquires PostgreSQL <c>FOR UPDATE</c> row locks on one or two existing wallets in a single
/// deterministic <c>ORDER BY "Id"</c> query. Callers that credit a refund to a student wallet that
/// may not exist yet must provision the row first via <c>IStudentWalletService.EnsureWalletExistsAsync</c>
/// before calling this helper so both wallets are locked in one ordered pass.
/// </summary>
public static class WalletLockHelper
{
    public static async Task<List<Wallet>> LockByUserIdsAsync(
        IAppDbContext context,
        ITransactionLock transactionLock,
        Guid firstUserId,
        Guid secondUserId,
        CancellationToken cancellationToken)
    {
        if (transactionLock.IsPostgres(context))
        {
            if (context.Database?.CurrentTransaction is null)
            {
                throw new InvalidOperationException(
                    "An active database transaction is required before acquiring PostgreSQL wallet locks.");
            }

            return await context.Wallets
                .FromSqlInterpolated($"SELECT * FROM \"Wallets\" WHERE \"UserId\" IN ({firstUserId}, {secondUserId}) ORDER BY \"Id\" FOR UPDATE")
                .ToListAsync(cancellationToken);
        }

        return await context.Wallets
            .Where(w => w.UserId == firstUserId || w.UserId == secondUserId)
            .OrderBy(w => w.Id)
            .ToListAsync(cancellationToken);
    }
}
