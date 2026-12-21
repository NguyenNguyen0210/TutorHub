using TutorHub.Application.Abstractions.Time;

namespace TutorHub.Infrastructure.Time;

public class SystemClock : IClock
{
    public DateTime UtcNow => DateTime.UtcNow;
}
