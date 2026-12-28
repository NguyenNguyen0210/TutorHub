using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TutorHub.Api.Contracts.Auth;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Models;
using TutorHub.Application.Features.Auth.ChangePassword;
using TutorHub.Application.Features.Auth.DTOs;
using TutorHub.Application.Features.Auth.ForgotPassword;
using TutorHub.Application.Features.Auth.GetMe;
using TutorHub.Application.Features.Auth.GoogleLogin;
using TutorHub.Application.Features.Auth.Login;
using TutorHub.Application.Features.Auth.Logout;
using TutorHub.Application.Features.Auth.RefreshToken;
using TutorHub.Application.Features.Auth.Register;
using TutorHub.Application.Features.Auth.ResetPassword;
using TutorHub.Application.Features.Auth.VerifyResetOtp;
using TutorHub.Domain.Enums;

namespace TutorHub.Api.Controllers;

[ApiController]
[Route("api/v1/auth")]
public class AuthController : ControllerBase
{
    private readonly ISender _sender;

    public AuthController(ISender sender)
    {
        _sender = sender;
    }

    /// <summary>
    /// Register a new student or tutor account.
    /// </summary>
    [HttpPost("register")]
    [ProducesResponseType(typeof(ApiResponse<RegisterResponseDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Register([FromBody] RegisterRequest request, CancellationToken cancellationToken)
    {
        if (!Enum.TryParse<UserRole>(request.Role, true, out var role))
        {
            throw new BadRequestException("Role must be Student or Tutor.");
        }

        var command = new RegisterCommand(request.Email, request.Password, request.FullName, request.Phone, role);
        var result = await _sender.Send(command, cancellationToken);

        return Ok(ApiResponse<RegisterResponseDto>.SuccessResult(result, "Account registered successfully."));
    }

    /// <summary>
    /// Log in with email and password.
    /// </summary>
    [HttpPost("login")]
    [ProducesResponseType(typeof(ApiResponse<AuthResponseDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Login([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new LoginCommand(request.Email, request.Password), cancellationToken);

        return Ok(ApiResponse<AuthResponseDto>.SuccessResult(result, "Logged in successfully."));
    }

    /// <summary>
    /// Refresh an expired access token using a valid refresh token (Rotation enabled).
    /// </summary>
    [HttpPost("refresh")]
    [ProducesResponseType(typeof(ApiResponse<RefreshTokenResponseDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> RefreshToken([FromBody] RefreshTokenRequest request, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new RefreshTokenCommand(request.RefreshToken), cancellationToken);

        return Ok(ApiResponse<RefreshTokenResponseDto>.SuccessResult(result, "Tokens refreshed successfully."));
    }

    /// <summary>
    /// Log out and revoke the specified refresh token.
    /// </summary>
    [HttpPost("logout")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Logout([FromBody] LogoutRequest request, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new LogoutCommand(request.RefreshToken), cancellationToken);

        return Ok(ApiResponse<bool>.SuccessResult(result, "Logged out successfully."));
    }

    /// <summary>
    /// Change the current user's password and revoke active sessions.
    /// </summary>
    [Authorize]
    [HttpPost("change-password")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new ChangePasswordCommand(request.CurrentPassword, request.NewPassword), cancellationToken);

        return Ok(ApiResponse<bool>.SuccessResult(result, "Password changed successfully."));
    }

    /// <summary>
    /// Request a 6-digit OTP code to reset password via email.
    /// </summary>
    [HttpPost("forgot-password")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest request, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new ForgotPasswordCommand(request.Email), cancellationToken);
        return Ok(ApiResponse<bool>.SuccessResult(
            result,
            "Nếu email này đã được đăng ký, bạn sẽ nhận được hướng dẫn đặt lại mật khẩu qua email."));
    }

    /// <summary>
    /// Verify the 6-digit OTP code and obtain a single-use reset token.
    /// </summary>
    [HttpPost("verify-reset-otp")]
    [ProducesResponseType(typeof(ApiResponse<string>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> VerifyResetOtp([FromBody] VerifyResetOtpRequest request, CancellationToken cancellationToken)
    {
        var resetToken = await _sender.Send(new VerifyResetOtpCommand(request.Email, request.Otp), cancellationToken);
        return Ok(ApiResponse<string>.SuccessResult(resetToken, "Xác thực mã OTP thành công."));
    }

    /// <summary>
    /// Reset the user password using a valid reset token.
    /// </summary>
    [HttpPost("reset-password")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new ResetPasswordCommand(request.Email, request.ResetToken, request.NewPassword), cancellationToken);
        return Ok(ApiResponse<bool>.SuccessResult(result, "Mật khẩu đã được đặt lại thành công. Vui lòng đăng nhập bằng mật khẩu mới."));
    }

    /// <summary>
    /// Sign in or register using a Google Identity Services ID Token.
    /// Returns 409 Conflict with ACCOUNT_LINK_REQUIRED if a local account already owns the email,
    /// or GOOGLE_REGISTRATION_REQUIRED if the Google account is new and no Role was supplied.
    /// </summary>
    [HttpPost("google")]
    [ProducesResponseType(typeof(ApiResponse<AuthResponseDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> GoogleLogin([FromBody] GoogleLoginRequest request, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new GoogleLoginCommand(request.IdToken, request.Role), cancellationToken);
        return Ok(ApiResponse<AuthResponseDto>.SuccessResult(result, "Logged in with Google successfully."));
    }

    /// <summary>
    /// Link a verified Google account to an existing local TutorHub account after verifying
    /// ownership with the existing TutorHub password.
    /// </summary>
    [HttpPost("google/link")]
    [ProducesResponseType(typeof(ApiResponse<AuthResponseDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> LinkGoogleAccount([FromBody] LinkGoogleAccountRequest request, CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new LinkGoogleAccountCommand(request.IdToken, request.Password), cancellationToken);
        return Ok(ApiResponse<AuthResponseDto>.SuccessResult(result, "Google account linked and logged in successfully."));
    }

    /// <summary>
    /// Get information about the currently authenticated user.
    /// </summary>
    [Authorize]
    [HttpGet("me")]
    [ProducesResponseType(typeof(ApiResponse<GetMeResponseDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetMe(CancellationToken cancellationToken)
    {
        var result = await _sender.Send(new GetMeQuery(), cancellationToken);
        return Ok(ApiResponse<GetMeResponseDto>.SuccessResult(result, "User profile retrieved successfully."));
    }
}
