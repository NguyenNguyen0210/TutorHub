using TutorHub.Application.Features.Tutors.DTOs;

namespace TutorHub.Api.Contracts.Tutors;

public record UpdateMySubjectsRequest(
    List<TutorSubjectItemDto> Subjects
);
