using System.Security.Claims;
using Finora.Application.DTOs.Auth;
using Finora.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Finora.Api.Controllers;

[ApiController]
[Route("api/couple-invitations")]
public class CoupleInvitationsController : ControllerBase
{
    private readonly ICoupleInvitationService _coupleInvitationService;
    private readonly IAuthService _authService;
    private readonly ILogger<CoupleInvitationsController> _logger;

    public CoupleInvitationsController(
        ICoupleInvitationService coupleInvitationService,
        IAuthService authService,
        ILogger<CoupleInvitationsController> logger)
    {
        _coupleInvitationService = coupleInvitationService;
        _authService = authService;
        _logger = logger;
    }

    private Guid? UserId
    {
        get
        {
            var id = User.FindFirstValue(ClaimTypes.NameIdentifier);
            return Guid.TryParse(id, out var guid) ? guid : null;
        }
    }

    public record CreateInvitationRequest
    {
        public string Email { get; init; } = string.Empty;
    }

    public record VerifyOtpRequest
    {
        public string Code { get; init; } = string.Empty;
        /// <summary>When true, migrates dados do agregado atual para o do convite. When false, o agregado atual tem de estar vazio.</summary>
        public bool MigratePersonalData { get; init; }
    }

    /// <summary>Invite partner by email (Couple plan). Sends signup link or OTP.</summary>
    [HttpPost]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Create([FromBody] CreateInvitationRequest request, CancellationToken cancellationToken)
    {
        if (UserId is not { } uid)
            return Unauthorized();

        try
        {
            await _coupleInvitationService.CreateInvitationAsync(uid, request.Email, cancellationToken);
            return NoContent();
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>A app chama isto ao sair da página dos planos: se tem Couple e ainda não convidou, cria o lembrete.</summary>
    [HttpPost("remind")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Remind(
        [FromServices] IHouseholdService households,
        [FromServices] INotificationGenerationService notifications,
        CancellationToken cancellationToken)
    {
        if (UserId is not { } uid)
            return Unauthorized();

        var household = await households.GetOrCreateForUserAsync(uid, cancellationToken);
        if (household != null)
            await notifications.RemindCoupleInviteAsync(household.Id, cancellationToken);
        return NoContent();
    }

    /// <summary>Validate invite token before registration (public).</summary>
    [HttpGet("validate")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> Validate([FromQuery] string token, CancellationToken cancellationToken)
    {
        var result = await _coupleInvitationService.ValidateInviteTokenAsync(token ?? string.Empty, cancellationToken);
        if (!result.Valid)
            return Ok(new { valid = false });

        return Ok(new
        {
            valid = true,
            inviterName = result.InviterName,
            householdName = result.HouseholdName,
            inviteeEmailMasked = result.InviteeEmailMasked
        });
    }

    /// <summary>Confirm OTP for existing account (logged-in user). Returns a new JWT with updated <c>household_id</c>.</summary>
    [HttpPost("verify-otp")]
    [Authorize]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<AuthResponse>> VerifyOtp([FromBody] VerifyOtpRequest request, CancellationToken cancellationToken)
    {
        if (UserId is not { } uid)
            return Unauthorized();

        try
        {
            await _coupleInvitationService.VerifyOtpAndJoinAsync(uid, request.Code, request.MigratePersonalData, cancellationToken);
            var auth = await _authService.RefreshTokenForUserAsync(uid, cancellationToken);
            return Ok(auth);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (Stripe.StripeException ex)
        {
            _logger.LogError(ex, "Stripe cancellation failed; joining the couple aborted");
            return StatusCode(StatusCodes.Status502BadGateway, new { code = "STRIPE_ERROR", message = "Não foi possível cancelar a subscrição no Stripe. Nada foi alterado; tente novamente." });
        }
    }
}
