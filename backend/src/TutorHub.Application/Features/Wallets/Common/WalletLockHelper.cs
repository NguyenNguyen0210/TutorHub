using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Concurrency;
using TutorHub.Domain.Entities;

namespace TutorHub.Application.Features.Wallets.Common;

/// <summary>
/// Acquires PostgreSQL <c>FOR UPDATE</c> row locks on one or two wallets in a single
/// deterministic <c>ORDER BY "Id"</c> query so flows that debit one wallet and credit
/// another (payment vs enrollment cancellation / dispute refund) never deadlock.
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
