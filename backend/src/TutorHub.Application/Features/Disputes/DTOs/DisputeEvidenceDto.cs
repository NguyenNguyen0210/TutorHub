using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Disputes.DTOs;

public class DisputeEvidenceDto
{
    public Guid Id { get; set; }
    public Guid DisputeId { get; set; }
    public Guid UploadedByUserId { get; set; }
    public Guid? ResponseId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string FileUrl { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public DateTime CreatedAt { get; set; }
}
