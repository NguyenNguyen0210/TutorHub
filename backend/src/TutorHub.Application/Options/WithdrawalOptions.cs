using System.ComponentModel.DataAnnotations;

namespace TutorHub.Application.Options;

/// <summary>
/// Platform withdrawal limit options bound from the "Withdrawal" configuration section
/// (or "Withdrawal__MinAmount" environment variable).
/// </summary>
public class WithdrawalOptions
{
    public const string SectionName = "Withdrawal";

    [Range(typeof(decimal), "1000", "1000000000", ErrorMessage = "Minimum withdrawal amount must be at least 1,000 VND.")]
    public decimal MinAmount { get; set; } = 50_000m;
}
