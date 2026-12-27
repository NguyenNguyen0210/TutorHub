using TutorHub.Application.Features.Disputes.DTOs;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Disputes.AdminGetDisputeInvestigation;

public class FinancialInvestigationDto
{
    public decimal DisputedGrossAmount { get; set; }
    public decimal OriginalPlatformFee { get; set; }
    public decimal OriginalTutorNet { get; set; }
    public decimal TutorAvailableBalance { get; set; }
    public decimal TutorWithdrawableBalance { get; set; }
    public bool IsPayoutReleased { get; set; }
}
