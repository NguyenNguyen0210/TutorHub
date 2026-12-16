using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.UnitTests.TestHelpers;

internal static class ServiceTestExtensions
{
    public static Service WithStatus(this Service service, ServiceStatus status)
    {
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
}
