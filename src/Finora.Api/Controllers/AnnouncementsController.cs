using Finora.Api.Extensions;
using Finora.Application.Interfaces;
using Finora.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Finora.Api.Controllers;

[ApiController]
[Route("api/announcements")]
[Authorize]
public class AnnouncementsController(IAnnouncementService announcements) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) =>
        User.GetUserId() is { } userId ? Ok(await announcements.GetPublishedAsync(userId, ct)) : Unauthorized();

    [HttpPost("seen")]
    public async Task<IActionResult> Seen(CancellationToken ct)
    {
        if (User.GetUserId() is not { } userId) return Unauthorized();
        await announcements.MarkSeenAsync(userId, ct);
        return NoContent();
    }

    /// <summary>Sem sessão porque é usada num &lt;img&gt;; só serve imagens de novidades já publicadas.</summary>
    [HttpGet("{id:guid}/image")]
    [AllowAnonymous]
    public async Task<IActionResult> Image(Guid id, CancellationToken ct)
    {
        var image = await announcements.GetImageAsync(id, includeDrafts: false, ct);
        if (image == null || ImageUpload.ContentType(image) is not { } contentType) return NotFound();
        Response.Headers.CacheControl = "public, max-age=86400";
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(image, contentType);
    }
}
