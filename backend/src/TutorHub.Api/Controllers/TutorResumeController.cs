using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TutorHub.Api.Contracts.Tutors;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.Tutors.Resume;

namespace TutorHub.Api.Controllers;

[ApiController]
[Authorize(Roles = "Tutor")]
[Route("api/v1/tutors/me")]
public class TutorResumeController(ISender sender) : ControllerBase
{
    [HttpGet("resume")]
    public async Task<ApiResponse<ResumeDto>> Get(CancellationToken ct) =>
        ApiResponse<ResumeDto>.SuccessResult(await sender.Send(new GetResumeQuery(), ct), "Tutor resume.");

    [HttpPost("educations")]
    public Task<ApiResponse<Guid>> Education([FromBody] SubmitEducationRequest request, CancellationToken ct) =>
        Execute(new SubmitEducationCommand(new EducationInput(
            request.Institution,
            request.DegreeLevel,
            request.Major,
            request.StudyStatus,
            request.StartYear,
            request.EndYear,
            request.EvidenceMediaId,
            request.ReplacesId)), ct);

    [HttpPost("certifications")]
    public Task<ApiResponse<Guid>> Certification([FromBody] SubmitCertificationRequest request, CancellationToken ct) =>
        Execute(new SubmitCertificationCommand(new CertificationInput(
            request.Title,
            request.Institution,
            request.IssuedAt,
            request.ExpiresAt,
            request.EvidenceMediaId,
            request.Score,
            request.ReplacesId)), ct);

    [HttpDelete("qualifications/{kind}/{id:guid}")]
    public Task<ApiResponse<Guid>> Withdraw(string kind, Guid id, CancellationToken ct) =>
        Execute(new RemoveQualificationCommand(kind, id), ct);

    [HttpPost("experiences")]
    public Task<ApiResponse<Guid>> AddExperience([FromBody] SaveExperienceRequest request, CancellationToken ct) =>
        Execute(new SaveExperienceCommand(null, new ExperienceInput(
            request.Organization,
            request.Position,
            request.StartDate,
            request.EndDate,
            request.Description)), ct);

    [HttpPut("experiences/{id:guid}")]
    public Task<ApiResponse<Guid>> EditExperience(Guid id, [FromBody] SaveExperienceRequest request, CancellationToken ct) =>
        Execute(new SaveExperienceCommand(id, new ExperienceInput(
            request.Organization,
            request.Position,
            request.StartDate,
            request.EndDate,
            request.Description)), ct);

    [HttpDelete("experiences/{id:guid}")]
    public Task<ApiResponse<Guid>> DeleteExperience(Guid id, CancellationToken ct) =>
        Execute(new DeleteExperienceCommand(id), ct);

    private async Task<ApiResponse<Guid>> Execute(IRequest<Guid> command, CancellationToken ct) =>
        ApiResponse<Guid>.SuccessResult(await sender.Send(command, ct), "Tutor resume updated.");
}
