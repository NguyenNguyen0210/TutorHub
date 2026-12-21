using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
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
    public Task<ApiResponse<Guid>> Education(EducationInput input, CancellationToken ct) =>
        Execute(new SubmitEducationCommand(input), ct);

    [HttpPost("certifications")]
    public Task<ApiResponse<Guid>> Certification(CertificationInput input, CancellationToken ct) =>
        Execute(new SubmitCertificationCommand(input), ct);

    [HttpDelete("qualifications/{kind}/{id:guid}")]
    public Task<ApiResponse<Guid>> Withdraw(string kind, Guid id, CancellationToken ct) =>
        Execute(new RemoveQualificationCommand(kind, id), ct);

    [HttpPost("experiences")]
    public Task<ApiResponse<Guid>> AddExperience(ExperienceInput input, CancellationToken ct) =>
        Execute(new SaveExperienceCommand(null, input), ct);

    [HttpPut("experiences/{id:guid}")]
    public Task<ApiResponse<Guid>> EditExperience(Guid id, ExperienceInput input, CancellationToken ct) =>
        Execute(new SaveExperienceCommand(id, input), ct);

    [HttpDelete("experiences/{id:guid}")]
    public Task<ApiResponse<Guid>> DeleteExperience(Guid id, CancellationToken ct) =>
        Execute(new DeleteExperienceCommand(id), ct);

    private async Task<ApiResponse<Guid>> Execute(IRequest<Guid> command, CancellationToken ct) =>
        ApiResponse<Guid>.SuccessResult(await sender.Send(command, ct), "Tutor resume updated.");
}
