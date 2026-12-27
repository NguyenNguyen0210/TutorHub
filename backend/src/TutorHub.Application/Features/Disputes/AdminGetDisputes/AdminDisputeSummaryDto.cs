using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Domain.Enums;
namespace TutorHub.Application.Features.Disputes.AdminGetDisputes;

public record AdminDisputeSummaryDto(int Total, int Open, int UnderReview, int Intervention);
