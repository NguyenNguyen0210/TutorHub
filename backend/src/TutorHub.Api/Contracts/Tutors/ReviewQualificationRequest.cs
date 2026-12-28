using System.ComponentModel.DataAnnotations;

namespace TutorHub.Api.Contracts.Tutors;

public record ReviewQualificationRequest(
    bool? Approve,
    [MaxLength(1000)] string? Reason = null
);
