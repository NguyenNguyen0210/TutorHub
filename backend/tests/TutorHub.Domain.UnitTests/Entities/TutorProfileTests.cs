using FluentAssertions;
using TutorHub.Domain.Entities;
using Xunit;

namespace TutorHub.Domain.UnitTests.Entities;

public class TutorProfileTests
{
    [Fact]
    public void TutorProfile_DefaultInitialization_ShouldHaveExpectedDefaults()
    {
        // Arrange & Act
        var profile = new TutorProfile();

        // Assert
        profile.TutorSubjects.Should().NotBeNull().And.BeEmpty();
        profile.Services.Should().NotBeNull().And.BeEmpty();
    }
}
