using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Disputes.DTOs;

public class DisputeResponseDto
{
    public Guid Id { get; set; }
    public Guid DisputeId { get; set; }
    public Guid AuthorUserId { get; set; }
    public string AuthorName { get; set; } = string.Empty;
    public UserRole AuthorRole { get; set; }
    public string Content { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
}
