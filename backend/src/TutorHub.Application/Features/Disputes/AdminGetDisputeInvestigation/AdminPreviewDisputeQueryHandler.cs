using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using TutorHub.Domain.Services;

namespace TutorHub.Application.Features.Disputes.AdminGetDisputeInvestigation;

public class AdminPreviewDisputeQueryHandler(IAppDbContext context)
    : IRequestHandler<AdminPreviewDisputeQuery, DisputeAllocationPreviewDto>
{
    public async Task<DisputeAllocationPreviewDto> Handle(AdminPreviewDisputeQuery request, CancellationToken cancellationToken)
    {
        // Lightweight LINQ projection: avoid loading full Dispute, Session, Enrollment, and Evidence graphs.
        var dispute = await context.Disputes
            .AsNoTracking()
            .Where(d => d.Id == request.DisputeId)
            .Select(d => new
            {
                d.Status,
                d.Session.SessionPrice,
                SessionStatus = d.Session.Status,
                d.Session.IsPayoutReleased,
                d.Session.Enrollment.PlatformFeeRate,
                HasEvidence = d.Evidences.Any()
            })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("Dispute", request.DisputeId);

        var unchanged = request.Decision == DisputeResolutionDecision.DismissedNoFinancialChange;
        DisputeAllocation allocation;
        try
        {
            allocation = DisputeFinancialCalculator.CalculateAllocation(
                dispute.SessionPrice,
                dispute.PlatformFeeRate,
                request.Decision,
                request.CustomRefundAmount);
        }
        catch (ArgumentException exception)
        {
            throw new BadRequestException(exception.Message);
        }

        string? blocked = null;
        if (!Dispute.CanResolveStatus(dispute.Status))
        {
            blocked = "Tranh chấp đã kết thúc hoặc không ở trạng thái có thể phân xử.";
        }
        else if (!unchanged && !dispute.HasEvidence)
        {
            blocked = "Chưa đủ căn cứ để phán quyết tài chính: cần bổ sung ít nhất một tệp bằng chứng vào vụ việc.";
        }
        else if (dispute.SessionStatus != SessionStatus.AwaitingPayout || dispute.IsPayoutReleased)
        {
            blocked = "Học phí buổi học không còn ở trạng thái chờ giải ngân. Không thể quyết toán lại khoản này.";
        }

        return new DisputeAllocationPreviewDto(
            Gross: dispute.SessionPrice,
            StudentRefund: allocation.StudentRefund,
            TutorNet: allocation.TutorNet,
            PlatformFee: allocation.PlatformFee,
            UnchangedAmount: unchanged ? dispute.SessionPrice : 0m,
            FeeRate: dispute.PlatformFeeRate,
            CanResolve: blocked == null,
            BlockReason: blocked);
    }
}
