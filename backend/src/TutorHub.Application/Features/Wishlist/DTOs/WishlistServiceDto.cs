namespace TutorHub.Application.Features.Wishlist.DTOs;

public class WishlistServiceDto
{
    public Guid Id { get; set; }
    public Guid ServiceId { get; set; }
    public bool IsAvailable { get; set; } = true;
    public Guid TutorProfileId { get; set; }
    public string TutorName { get; set; } = default!;
    public string? TutorAvatar { get; set; }
    public string Title { get; set; } = default!;
    public string? Description { get; set; }
    public decimal Price { get; set; }
    public int TotalSessions { get; set; }
    public int SessionDurationMinutes { get; set; }
    public string? CoverImageUrl { get; set; }
    public string SubjectName { get; set; } = default!;
    public DateTime FavoritedAt { get; set; }
}
