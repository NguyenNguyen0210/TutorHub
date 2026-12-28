using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TutorHub.Api.Contracts.Tutors;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.Tutors.Resume;

namespace TutorHub.Api.Controllers.Admin;

[ApiController]
[Authorize(Roles = "Admin")]
[Route("api/v1/admin/tutor-qualifications")]
public class AdminQualificationsController(ISender sender) : ControllerBase
{
    [HttpGet]
    public async Task<ApiResponse<List<QualificationDto>>> Pending(CancellationToken ct) =>
        ApiResponse<List<QualificationDto>>.SuccessResult(await sender.Send(new GetPendingQualificationsQuery(), ct), "Pending qualifications.");

    [HttpPost("{kind}/{id:guid}/review")]
    public async Task<ApiResponse<Guid>> Review(string kind, Guid id, [FromBody] ReviewQualificationRequest request, CancellationToken ct) =>
        ApiResponse<Guid>.SuccessResult(
            await sender.Send(new ReviewQualificationCommand(kind, id, new ReviewInput(request.Approve, request.Reason)), ct),
            "Review recorded.");
}
