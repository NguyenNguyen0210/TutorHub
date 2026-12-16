using TutorHub.Domain.Enums;

namespace TutorHub.Domain.Services;

public sealed record DisputeAllocation(
    decimal StudentRefund,
    decimal TutorGross,
    decimal PlatformFee,
    decimal TutorNet);

/// <summary>
/// Domain service calculating financial division (student refund vs tutor release) upon dispute resolution.
/// Preserves money conservation: StudentRefund + PlatformFee + TutorNet == GrossAmount for all financial outcomes.
/// </summary>
public static class DisputeFinancialCalculator
{
    public static DisputeAllocation CalculateAllocation(
        decimal grossAmount,
        decimal feeRate,
        DisputeResolutionDecision decision,
        decimal? customRefundAmount = null)
    {
        var (studentRefund, tutorGross) = CalculateFinancialSplit(grossAmount, decision, customRefundAmount);
        var (platformFee, tutorNet) = PlatformFeeCalculator.SplitGross(tutorGross, feeRate);
        return new DisputeAllocation(studentRefund, tutorGross, platformFee, tutorNet);
    }

    public static (decimal StudentRefund, decimal TutorGrossRelease) CalculateFinancialSplit(
        decimal grossAmount,
        DisputeResolutionDecision decision,
        decimal? customRefundAmount = null)
    {
        if (grossAmount < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(grossAmount), grossAmount, "Gross amount cannot be negative.");
        }

        switch (decision)
        {
            case DisputeResolutionDecision.StudentWinsFullRefund:
                return (StudentRefund: grossAmount, TutorGrossRelease: 0m);

            case DisputeResolutionDecision.StudentWinsPartialRefund:
                if (!customRefundAmount.HasValue)
                {
                    throw new ArgumentException("CustomRefundAmount is required for partial refund.", nameof(customRefundAmount));
                }

                var refund = customRefundAmount.Value;
                if (decimal.Round(refund, 2, MidpointRounding.AwayFromZero) != refund)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(customRefundAmount),
                        refund,
                        "Partial refund amount cannot have more than 2 decimal places.");
                }

                if (refund <= 0m || refund >= grossAmount)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(customRefundAmount),
                        refund,
                        $"Partial refund amount must be between 0 and {grossAmount}.");
                }

                return (StudentRefund: refund, TutorGrossRelease: grossAmount - refund);

            case DisputeResolutionDecision.TutorWinsReleaseEarning:
                return (StudentRefund: 0m, TutorGrossRelease: grossAmount);

            case DisputeResolutionDecision.DismissedNoFinancialChange:
                return (StudentRefund: 0m, TutorGrossRelease: 0m);

            default:
                throw new ArgumentOutOfRangeException(nameof(decision), decision, "Unsupported dispute resolution decision.");
        }
    }
}
