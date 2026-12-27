using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Common.Files;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Media.GetPublicDemoVideo;

public record GetPublicDemoVideoQuery(Guid MediaId) : IRequest<string>;
