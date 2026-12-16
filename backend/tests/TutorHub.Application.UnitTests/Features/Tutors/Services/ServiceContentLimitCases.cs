using Xunit;

namespace TutorHub.Application.UnitTests.Features.Tutors.Services;

public class ServiceContentLimitCases : TheoryData<string?, string[]?, string?, string>
{
    public ServiceContentLimitCases()
    {
        Add(new string('a', 201), null, null, "ShortDescription");
        Add(null, Enumerable.Range(1, 11).Select(i => $"tag{i}").ToArray(), null, "Tags");
        Add(null, new[] { new string('a', 31) }, null, "Tags[0]");
        Add(null, null, "https://example.com/" + new string('a', 1000), "CoverImageUrl");
    }
}
