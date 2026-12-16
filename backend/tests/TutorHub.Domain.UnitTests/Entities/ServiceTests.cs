using FluentAssertions;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using Xunit;

namespace TutorHub.Domain.UnitTests.Entities;

public class ServiceTests
{
    private static Service CreateInStatus(ServiceStatus status)
    {
        var service = new Service();
        switch (status)
        {
            case ServiceStatus.Draft:
                break;
            case ServiceStatus.Published:
                service.Publish();
                break;
            case ServiceStatus.Paused:
                service.Publish();
                service.Pause();
                break;
            case ServiceStatus.Unpublished:
                service.Publish();
                service.Unpublish();
                break;
            case ServiceStatus.SuspendedByAdmin:
                service.Publish();
                service.SuspendByAdmin();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(status));
        }

        return service;
    }

    [Fact]
    public void NewService_ShouldDefaultToDraftStatus()
    {
        var service = new Service
        {
            Id = Guid.NewGuid(),
            TutorProfileId = Guid.NewGuid(),
            SubjectId = Guid.NewGuid(),
            Title = "Math tutoring package",
            Description = "10 comprehensive lessons",
            TotalSessions = 10,
            SessionDurationMinutes = 60,
            Price = 3500000m,
        };

        service.Status.Should().Be(ServiceStatus.Draft);
        service.CreatedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(2));
        service.UpdatedAt.Should().BeNull();
    }

    [Fact]
    public void Publish_FromDraft_ShouldTransitionToPublished()
    {
        var service = CreateInStatus(ServiceStatus.Draft);

        service.Publish();

        service.Status.Should().Be(ServiceStatus.Published);
        service.UpdatedAt.Should().NotBeNull();
        service.UpdatedAt.Value.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Publish_FromUnpublished_ShouldTransitionToPublished()
    {
        var service = CreateInStatus(ServiceStatus.Unpublished);

        service.Publish();

        service.Status.Should().Be(ServiceStatus.Published);
        service.UpdatedAt.Should().NotBeNull();
    }

    [Fact]
    public void Publish_WhenAlreadyPublished_ShouldThrowInvalidOperationException()
    {
        var service = CreateInStatus(ServiceStatus.Published);

        var act = () => service.Publish();

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Service is already published.");
    }

    [Fact]
    public void Publish_WhenPaused_ShouldThrowInvalidOperationException()
    {
        var service = CreateInStatus(ServiceStatus.Paused);

        var act = () => service.Publish();

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("A paused service must be resumed, not republished.");
    }

    [Fact]
    public void Publish_WhenSuspendedByAdmin_ShouldThrowInvalidOperationException()
    {
        var service = CreateInStatus(ServiceStatus.SuspendedByAdmin);

        var act = () => service.Publish();

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*suspended by an administrator*");
    }

    [Fact]
    public void Unpublish_FromPublished_ShouldTransitionToUnpublished()
    {
        var service = CreateInStatus(ServiceStatus.Published);

        service.Unpublish();

        service.Status.Should().Be(ServiceStatus.Unpublished);
        service.UpdatedAt.Should().NotBeNull();
        service.UpdatedAt.Value.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Unpublish_FromDraft_ShouldThrowInvalidOperationException()
    {
        var service = CreateInStatus(ServiceStatus.Draft);

        var act = () => service.Unpublish();

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Draft service cannot be unpublished.");
    }

    [Fact]
    public void Unpublish_WhenAlreadyUnpublished_ShouldThrowInvalidOperationException()
    {
        var service = CreateInStatus(ServiceStatus.Unpublished);

        var act = () => service.Unpublish();

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Service is already unpublished.");
    }

    [Fact]
    public void Unpublish_WhenSuspendedByAdmin_ShouldThrowInvalidOperationException()
    {
        var service = CreateInStatus(ServiceStatus.SuspendedByAdmin);

        var act = () => service.Unpublish();

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*suspended by an administrator*");
    }

    [Theory]
    [InlineData(ServiceStatus.Published)]
    [InlineData(ServiceStatus.Paused)]
    public void SuspendByAdmin_FromPublishedOrPaused_ShouldTransitionToSuspendedByAdmin(ServiceStatus initial)
    {
        var service = CreateInStatus(initial);

        service.SuspendByAdmin();

        service.Status.Should().Be(ServiceStatus.SuspendedByAdmin);
        service.UpdatedAt.Should().NotBeNull();
    }

    [Theory]
    [InlineData(ServiceStatus.Draft)]
    [InlineData(ServiceStatus.Unpublished)]
    [InlineData(ServiceStatus.SuspendedByAdmin)]
    public void SuspendByAdmin_FromInvalidStatus_ShouldThrowInvalidOperationException(ServiceStatus initial)
    {
        var service = CreateInStatus(initial);

        var act = () => service.SuspendByAdmin();

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void UnsuspendByAdmin_FromSuspendedByAdmin_ShouldTransitionToUnpublished()
    {
        var service = CreateInStatus(ServiceStatus.SuspendedByAdmin);

        service.UnsuspendByAdmin();

        service.Status.Should().Be(ServiceStatus.Unpublished);
        service.UpdatedAt.Should().NotBeNull();
    }

    [Theory]
    [InlineData(ServiceStatus.Draft)]
    [InlineData(ServiceStatus.Published)]
    [InlineData(ServiceStatus.Paused)]
    [InlineData(ServiceStatus.Unpublished)]
    public void UnsuspendByAdmin_FromNonSuspended_ShouldThrowInvalidOperationException(ServiceStatus initial)
    {
        var service = CreateInStatus(initial);

        var act = () => service.UnsuspendByAdmin();

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void SoftDelete_WhenSuspendedByAdmin_PreservesSuspendedByAdminStatus()
    {
        var service = CreateInStatus(ServiceStatus.SuspendedByAdmin);
        var now = new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);

        service.SoftDelete(Guid.NewGuid(), now);
        service.Restore(now.AddHours(1));

        service.Status.Should().Be(ServiceStatus.SuspendedByAdmin);
    }

    [Fact]
    public void Pause_FromPublished_ShouldTransitionToPaused()
    {
        var service = CreateInStatus(ServiceStatus.Published);

        service.Pause();

        service.Status.Should().Be(ServiceStatus.Paused);
        service.UpdatedAt.Should().NotBeNull();
        service.UpdatedAt.Value.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(2));
    }

    [Theory]
    [InlineData(ServiceStatus.Draft)]
    [InlineData(ServiceStatus.Unpublished)]
    [InlineData(ServiceStatus.Paused)]
    [InlineData(ServiceStatus.SuspendedByAdmin)]
    public void Pause_FromNonPublished_ShouldThrowInvalidOperationException(ServiceStatus status)
    {
        var service = CreateInStatus(status);

        var act = () => service.Pause();

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Resume_FromPaused_ShouldTransitionToPublished()
    {
        var service = CreateInStatus(ServiceStatus.Paused);

        service.Resume();

        service.Status.Should().Be(ServiceStatus.Published);
        service.UpdatedAt.Should().NotBeNull();
        service.UpdatedAt.Value.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(2));
    }

    [Theory]
    [InlineData(ServiceStatus.Draft)]
    [InlineData(ServiceStatus.Published)]
    [InlineData(ServiceStatus.Unpublished)]
    [InlineData(ServiceStatus.SuspendedByAdmin)]
    public void Resume_FromNonPaused_ShouldThrowInvalidOperationException(ServiceStatus status)
    {
        var service = CreateInStatus(status);

        var act = () => service.Resume();

        act.Should().Throw<InvalidOperationException>();
    }
}
