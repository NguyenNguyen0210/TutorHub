using System.ComponentModel.DataAnnotations;

namespace TutorHub.Application.Options;

/// <summary>
/// Platform fee configuration options bound from <c>PlatformFee:Rate</c>
/// (environment variable <c>PlatformFee__Rate</c>).
/// </summary>
public class PlatformFeeOptions : IValidatableObject
{
    public const string SectionName = "PlatformFee";

    [Required(ErrorMessage = "PlatformFee:Rate is required.")]
    [Range(typeof(decimal), "0", "0.9999", ErrorMessage = "PlatformFee:Rate must be between 0 and 0.9999.")]
    public decimal? Rate { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Rate.HasValue && decimal.Round(Rate.Value, 4) != Rate.Value)
        {
            yield return new ValidationResult(
                "PlatformFee:Rate cannot have more than 4 decimal places (must match numeric(5,4)).",
                [nameof(Rate)]);
        }
    }
}
