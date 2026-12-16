using MediatR;
using TutorHub.Application.Features.Enrollments.DTOs;

namespace TutorHub.Application.Features.Enrollments.GetEnrollmentById;

public record GetEnrollmentByIdQuery(
    Guid EnrollmentId
) : IRequest<EnrollmentDetailDto>;
