using Finora.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Finora.Api.Controllers;

/// <summary>
/// Stripe webhook receiver. Anonymous (Stripe is unauthenticated) but gated by signature verification —
/// only Stripe can produce a valid signature for our webhook secret. This is the durable source of truth
/// for plan changes; the post-checkout sync is just a best-effort fast path.
/// </summary>
[ApiController]
[Route("api/stripe")]
[AllowAnonymous]
[DisableRateLimiting]
public class StripeWebhookController : ControllerBase
{
    private readonly IStripeService _stripeService;
    private readonly ILogger<StripeWebhookController> _logger;

    public StripeWebhookController(IStripeService stripeService, ILogger<StripeWebhookController> logger)
    {
        _stripeService = stripeService;
        _logger = logger;
    }

    [HttpPost("webhooks")]
    [RequestSizeLimit(512 * 1024)] // endpoint anónimo e sem rate limit: não aceitar corpos grandes
    public async Task<IActionResult> Handle(CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(Request.Body);
        var json = await reader.ReadToEndAsync(cancellationToken);
        var signature = Request.Headers["Stripe-Signature"].ToString();

        try
        {
            // false = bad/forged signature or malformed event.
            return await _stripeService.HandleWebhookAsync(json, signature, cancellationToken) ? Ok() : BadRequest();
        }
        catch (Exception ex)
        {
            // Unexpected processing error — 500 makes Stripe retry the delivery.
            _logger.LogError(ex, "Stripe webhook processing failed");
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
}
