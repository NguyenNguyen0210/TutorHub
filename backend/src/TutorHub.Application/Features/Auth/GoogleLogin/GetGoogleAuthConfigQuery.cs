using MediatR;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Features.Auth.DTOs;

namespace TutorHub.Application.Features.Auth.GoogleLogin;

public sealed record GetGoogleAuthConfigQuery : IRequest<GoogleAuthConfigDto>;

public sealed class GetGoogleAuthConfigQueryHandler : IRequestHandler<GetGoogleAuthConfigQuery, GoogleAuthConfigDto>
{
    private readonly IGoogleTokenVerifier _verifier;

    public GetGoogleAuthConfigQueryHandler(IGoogleTokenVerifier verifier)
    {
        _verifier = verifier;
    }

    public Task<GoogleAuthConfigDto> Handle(GetGoogleAuthConfigQuery request, CancellationToken cancellationToken)
    {
        var enabled = _verifier.IsConfigured;
        return Task.FromResult(new GoogleAuthConfigDto(enabled, enabled ? _verifier.ClientId : null));
    }
}
