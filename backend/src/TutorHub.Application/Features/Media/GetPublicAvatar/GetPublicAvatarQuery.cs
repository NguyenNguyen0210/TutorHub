using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Common.Files;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.Features.Media.GetPublicAvatar;

public record GetPublicAvatarQuery(Guid MediaId) : IRequest<string>;
