using System.Net;

namespace TutorHub.Application.Common.Exceptions;

public class TooManyRequestsException : AppException
{
    public TooManyRequestsException(string message)
        : base(message, HttpStatusCode.TooManyRequests)
    {
    }
}
