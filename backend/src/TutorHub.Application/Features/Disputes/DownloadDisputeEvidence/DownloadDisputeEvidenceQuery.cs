using System.Text.RegularExpressions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Disputes.DownloadDisputeEvidence;

public record DownloadDisputeEvidenceQuery(Guid DisputeId, Guid EvidenceId) : IRequest<DisputeEvidenceFile>;
