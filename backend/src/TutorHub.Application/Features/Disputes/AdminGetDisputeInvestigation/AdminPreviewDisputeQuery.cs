using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.Services;

namespace TutorHub.Application.Features.Disputes.AdminGetDisputeInvestigation;

public record AdminPreviewDisputeQuery(
    Guid DisputeId,
    DisputeResolutionDecision Decision,
    decimal? CustomRefundAmount = null) : IRequest<DisputeAllocationPreviewDto>;
