using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Finora.Api.Extensions;
using Finora.Application.DTOs.Auth;
using Finora.Application.Exceptions;
using Finora.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Finora.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AuthController : ControllerBase
{
    private readonly IAuthService _authService;
    private readonly IBackgroundTaskQueue _backgroundTasks;

    public AuthController(IAuthService authService, IBackgroundTaskQueue backgroundTasks)
    {
        _authService = authService;
        _backgroundTasks = backgroundTasks;
    }

    /// <summary>
    /// Register a new user.
    /// </summary>
    [HttpPost("register")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Register([FromBody] RegisterRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _authService.RegisterAsync(request, cancellationToken);

            // Fluxo normal: conta criada por confirmar — não inicia sessão.
            if (result.RequiresEmailConfirmation)
            {
                return Ok(new
                {
                    requiresEmailConfirmation = true,
                    email = result.Email,
                    message = "Conta criada. Enviámos um email para confirmar o seu endereço."
                });
            }

            // Convite de casal: email já confirmado → devolve a sessão.
            return Ok(result.Auth);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("Já existe") || ex.Message.Contains("Convite"))
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Login with email and password.
    /// </summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<AuthResponse>> Login([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _authService.LoginAsync(request, HttpContext.Connection.RemoteIpAddress?.ToString(), cancellationToken);
            return Ok(response);
        }
        catch (EmailNotConfirmedException ex)
        {
            // Credenciais válidas mas email por confirmar → 403 com código para a UI reagir.
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                code = "EMAIL_NOT_CONFIRMED",
                email = ex.Email,
                message = ex.Message
            });
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Request a password-reset link by email. Always returns 200 (no email enumeration).
    /// </summary>
    [HttpPost("forgot-password")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        // Tudo em segundo plano (incl. procurar a conta): o tempo de resposta não revela se o email existe.
        var email = request.Email;
        if (!_backgroundTasks.TryEnqueue("pedido de recuperação de password",
                (services, ct) => services.GetRequiredService<IAuthService>().RequestPasswordResetAsync(email, ct)))
            await _authService.RequestPasswordResetAsync(email, cancellationToken);

        return Ok(new { message = "Se existir uma conta com esse email, enviámos um link para redefinir a palavra-passe." });
    }

    /// <summary>
    /// Set a new password using a valid reset token from the email link.
    /// </summary>
    [HttpPost("reset-password")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        try
        {
            await _authService.ResetPasswordAsync(request.Token, request.NewPassword, cancellationToken);
            return Ok(new { message = "Palavra-passe alterada com sucesso." });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Confirm the user's email from the token in the email link.
    /// </summary>
    [HttpPost("confirm-email")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ConfirmEmail([FromBody] ConfirmEmailRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        try
        {
            await _authService.ConfirmEmailAsync(request.Token, cancellationToken);
            return Ok(new { message = "Email confirmado com sucesso. Já pode iniciar sessão." });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Resend the email-confirmation link. Always returns 200 (no email enumeration).
    /// </summary>
    [HttpPost("resend-email-confirmation")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> ResendEmailConfirmation([FromBody] ResendEmailConfirmationRequest request, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        // Em segundo plano pelo mesmo motivo do forgot-password (sem enumeração por tempo de resposta).
        var email = request.Email;
        if (!_backgroundTasks.TryEnqueue("reenvio da confirmação de email",
                (services, ct) => services.GetRequiredService<IAuthService>().RequestEmailConfirmationAsync(email, ct)))
            await _authService.RequestEmailConfirmationAsync(email, cancellationToken);

        return Ok(new { message = "Se a conta existir e ainda não estiver confirmada, enviámos um novo email de confirmação." });
    }

    /// <summary>
    /// Exchange a refresh token for a new access + refresh token pair.
    /// </summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    [EnableRateLimiting("refresh")]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<AuthResponse>> Refresh([FromBody] RefreshTokenRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _authService.RefreshTokenAsync(request.RefreshToken, cancellationToken);
            return Ok(response);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Unauthorized(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Terminar sessão: revoga o refresh token no servidor (um token roubado deixa de servir).
    /// Responde sempre 204 — não revela se o token existia.
    /// </summary>
    [HttpPost("logout")]
    [AllowAnonymous]
    [EnableRateLimiting("refresh")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout([FromBody] RefreshTokenRequest request, CancellationToken cancellationToken)
    {
        await _authService.RevokeRefreshTokenAsync(request.RefreshToken, cancellationToken);
        return NoContent();
    }

    /// <summary>
    /// Get current user info (requires authentication).
    /// </summary>
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public IActionResult GetCurrentUser()
    {
        var id = User.GetUserId();
        var email = User.FindFirst(ClaimTypes.Email)?.Value
            ?? User.FindFirst(JwtRegisteredClaimNames.Email)?.Value
            ?? User.FindFirst("email")?.Value;

        if (id == null)
            return Unauthorized();

        return Ok(new
        {
            id = id.Value.ToString(),
            email = email
        });
    }

    /// <summary>
    /// Get full profile from database (requires authentication).
    /// </summary>
    [HttpGet("profile")]
    [Authorize]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<UserDto>> GetProfile(CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Unauthorized();

        var dto = await _authService.GetProfileAsync(userId, cancellationToken);
        return dto == null ? NotFound() : Ok(dto);
    }

    /// <summary>
    /// Update profile (name and gender). Email is not changed here.
    /// </summary>
    [HttpPut("profile")]
    [Authorize]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<UserDto>> UpdateProfile([FromBody] UpdateProfileRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Unauthorized();

        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        var dto = await _authService.UpdateProfileAsync(userId, request, cancellationToken);
        return dto == null ? NotFound() : Ok(dto);
    }

    /// <summary>
    /// Mudar a palavra-passe com sessão iniciada. Termina as outras sessões e devolve tokens novos para esta.
    /// Palavra-passe atual errada → 400 (não 401: o cliente tentaria renovar a sessão).
    /// </summary>
    [HttpPost("change-password")]
    [Authorize]
    [EnableRateLimiting("auth")]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<AuthResponse>> ChangePassword([FromBody] ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Unauthorized();

        try
        {
            return Ok(await _authService.ChangePasswordAsync(userId, request, HttpContext.Connection.RemoteIpAddress?.ToString(), cancellationToken));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>Set the account language (app, emails and reports).</summary>
    [HttpPut("language")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SetLanguage([FromBody] SetLanguageRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId))
            return Unauthorized();

        await _authService.SetLanguageAsync(userId, request.Language, cancellationToken);
        return NoContent();
    }

    private bool TryGetUserId(out Guid userId)
    {
        userId = default;
        var id = User.GetUserId();
        if (id == null)
            return false;
        userId = id.Value;
        return true;
    }
}
