namespace TutorHub.Application.Features.Sessions.Payouts;

public interface ISessionPayoutService
{
    Task<int> ProcessDueSessionsAsync(CancellationToken cancellationToken);
}
