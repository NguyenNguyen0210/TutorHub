using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Common.Search;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Services.GetAdminServices;

public record AdminServiceDto(Guid Id, string Title, string Description, string? LearningScope, string? ExpectedOutcome,
    string? CurriculumJson, Guid TutorUserId, Guid TutorProfileId, string TutorName, string SubjectName,
    decimal Price, int TotalSessions, int SessionDurationMinutes, ServiceStatus Status, DateTime CreatedAt,
    int ActiveEnrollmentCount);
