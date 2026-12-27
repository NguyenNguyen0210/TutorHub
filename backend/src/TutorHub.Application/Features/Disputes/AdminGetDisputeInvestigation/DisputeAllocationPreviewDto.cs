using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.Services;

namespace TutorHub.Application.Features.Disputes.AdminGetDisputeInvestigation;

public record DisputeAllocationPreviewDto(
    decimal Gross,
    decimal StudentRefund,
    decimal TutorNet,
    decimal PlatformFee,
    decimal UnchangedAmount,
    decimal FeeRate,
    bool CanResolve,
    string? BlockReason);
