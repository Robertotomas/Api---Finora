using System.ComponentModel.DataAnnotations;
using Finora.Api.Extensions;
using Finora.Application.DTOs.Announcements;
using Finora.Application.DTOs.Feedback;
using Finora.Application.DTOs.TaxDates;
using Finora.Application.Interfaces;
using Finora.Domain.Enums;
using Finora.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Finora.Api.Controllers;

/// <summary>Backoffice. Escondido do Swagger, que é público. Ver <see cref="AdminOnlyAttribute"/>.</summary>
[ApiController]
[Route("api/admin")]
[Authorize]
[AdminOnly]
[ApiExplorerSettings(IgnoreApi = true)]
public class AdminController(
    AdminAccess access,
    IFeedbackService feedback,
    IAnnouncementService announcements,
    ITaxDateService taxDates,
    IAdminStatsService stats,
    IBackgroundTaskQueue backgroundTasks,
    ILogger<AdminController> logger) : ControllerBase
{
    public record CodeRequest([Required, MaxLength(12)] string Code);
    public record StatusRequest([EnumDataType(typeof(FeedbackStatus))] FeedbackStatus Status);
    public record ReplyRequest([Required, MaxLength(4000)] string Reply);

    private string? ClientIp => HttpContext.Connection.RemoteIpAddress?.ToString();

    // ── Sessão de administração ──

    [HttpGet("session")]
    [BeforeAdminCode]
    public IActionResult Session() => Ok(new
    {
        codeRequired = access.RequiresCode,
        active = !access.RequiresCode || access.ValidateSession(User.GetUserId()!.Value, Request.Headers[AdminOnlyAttribute.SessionHeader], DateTime.UtcNow)
    });

    [HttpPost("session")]
    [BeforeAdminCode]
    public IActionResult OpenSession([FromBody] CodeRequest request)
    {
        var result = access.Verify(User.GetUserId()!.Value, request.Code, DateTime.UtcNow, out var token);
        if (result == AdminCodeResult.Ok)
        {
            logger.LogInformation("Entrada no /admin a partir de {Ip}.", ClientIp);
            return Ok(new { token });
        }

        logger.LogWarning("Código errado no /admin a partir de {Ip} ({Result}).", ClientIp, result);
        if (result == AdminCodeResult.JustLocked)
        {
            var ip = ClientIp ?? "?";
            // Quem chega aqui já tem a palavra-passe da conta: vale a pena avisar o dono.
            backgroundTasks.TryEnqueue("alerta de segurança do /admin",
                (services, ct) => services.GetRequiredService<IEmailService>().SendAdminLockedAsync(access.Email, ip, ct));
        }
        return result == AdminCodeResult.Invalid
            ? BadRequest(new { message = "Código incorreto." })
            : StatusCode(StatusCodes.Status403Forbidden, new { code = "ADMIN_LOCKED", message = "Demasiadas tentativas. Tente novamente dentro de 30 minutos." });
    }

    [HttpDelete("session")]
    public IActionResult CloseSession()
    {
        access.EndSession();
        return NoContent();
    }

    // ── Dashboard (só totais) ──

    [HttpGet("stats")]
    public async Task<IActionResult> Stats(CancellationToken ct) => Ok(await stats.GetAsync(ct));

    /// <summary>Emails, cotações e relatórios. Também lida pelo sino, de minuto a minuto.</summary>
    [HttpGet("health")]
    [AutomaticRequest]
    public async Task<IActionResult> Health(CancellationToken ct) => Ok(await stats.GetHealthAsync(ct));

    /// <summary>À parte das estatísticas: depende do Stripe, que pode falhar ou demorar.</summary>
    [HttpGet("revenue")]
    public async Task<IActionResult> Revenue(CancellationToken ct)
    {
        try
        {
            return await stats.GetRevenueAsync(ct) is { } revenue ? Ok(revenue) : NoContent();
        }
        catch (Stripe.StripeException ex)
        {
            logger.LogWarning(ex, "Não foi possível ler a receita do Stripe.");
            return StatusCode(StatusCodes.Status502BadGateway, new { code = "STRIPE_ERROR" });
        }
    }

    // ── Pedidos ──

    /// <summary>Pedidos novos para o sino.</summary>
    [HttpGet("inbox")]
    [AutomaticRequest]
    public async Task<IActionResult> Inbox(CancellationToken ct)
    {
        var page = await feedback.ListAsync(FeedbackStatus.New, null, 1, ct);
        return Ok(new { count = page.Total, items = page.Items.Take(8) });
    }

    [HttpGet("feedback")]
    public async Task<IActionResult> ListFeedback([FromQuery] FeedbackStatus? status, [FromQuery] FeedbackType? type, [FromQuery] int page = 1, CancellationToken ct = default) =>
        Ok(await feedback.ListAsync(status, type, page, ct));

    [HttpGet("feedback/{id:guid}")]
    public async Task<IActionResult> GetFeedback(Guid id, CancellationToken ct) =>
        await feedback.GetAsync(id, ct) is { } ticket ? Ok(ticket) : NotFound();

    [HttpGet("feedback/{id:guid}/screenshot")]
    public async Task<IActionResult> Screenshot(Guid id, CancellationToken ct) =>
        ImageResult(await feedback.GetScreenshotAsync(id, ct));

    [HttpPut("feedback/{id:guid}/status")]
    public async Task<IActionResult> SetStatus(Guid id, [FromBody] StatusRequest request, CancellationToken ct) =>
        await feedback.SetStatusAsync(id, request.Status, ct)
            ? NoContent()
            : Conflict(new { message = "Este pedido já foi respondido." });

    [HttpPost("feedback/{id:guid}/reply")]
    public async Task<IActionResult> Reply(Guid id, [FromBody] ReplyRequest request, CancellationToken ct) =>
        await feedback.ReplyAsync(id, request.Reply.Trim(), ct) switch
        {
            ReplyResult.Ok => NoContent(),
            ReplyResult.AlreadyReplied => Conflict(new { message = "Este pedido já foi respondido." }),
            _ => NotFound()
        };

    // ── Novidades ──

    [HttpGet("announcements")]
    public async Task<IActionResult> ListAnnouncements(CancellationToken ct) => Ok(await announcements.ListAllAsync(ct));

    [HttpPost("announcements")]
    public Task<IActionResult> CreateAnnouncement([FromBody] SaveAnnouncementRequest request, CancellationToken ct) => SaveAsync(null, request, ct);

    [HttpPut("announcements/{id:guid}")]
    public Task<IActionResult> UpdateAnnouncement(Guid id, [FromBody] SaveAnnouncementRequest request, CancellationToken ct) => SaveAsync(id, request, ct);

    [HttpPost("announcements/{id:guid}/publish")]
    public async Task<IActionResult> Publish(Guid id, CancellationToken ct) => OkOrNotFound(await announcements.SetPublishedAsync(id, true, ct));

    [HttpPost("announcements/{id:guid}/unpublish")]
    public async Task<IActionResult> Unpublish(Guid id, CancellationToken ct) => OkOrNotFound(await announcements.SetPublishedAsync(id, false, ct));

    [HttpDelete("announcements/{id:guid}")]
    public async Task<IActionResult> DeleteAnnouncement(Guid id, CancellationToken ct) =>
        await announcements.DeleteAsync(id, ct) ? NoContent() : NotFound();

    [HttpGet("announcements/{id:guid}/image")]
    public async Task<IActionResult> AnnouncementImage(Guid id, CancellationToken ct) =>
        ImageResult(await announcements.GetImageAsync(id, includeDrafts: true, ct));

    [HttpPut("announcements/{id:guid}/image")]
    [RequestSizeLimit(ImageUpload.MaxBytes + 64 * 1024)]
    public async Task<IActionResult> SetAnnouncementImage(Guid id, IFormFile file, CancellationToken ct)
    {
        var image = await file.ReadImageAsync(ct);
        return image == null
            ? BadRequest(new { message = "A imagem tem de ser JPEG ou PNG e ter no máximo 3 MB." })
            : OkOrNotFound(await announcements.SetImageAsync(id, image, ct));
    }

    [HttpDelete("announcements/{id:guid}/image")]
    public async Task<IActionResult> RemoveAnnouncementImage(Guid id, CancellationToken ct) => OkOrNotFound(await announcements.SetImageAsync(id, null, ct));

    // ── Datas fiscais do Calendário ──

    [HttpGet("tax-dates")]
    public async Task<IActionResult> ListTaxDates(CancellationToken ct) => Ok(await taxDates.ListForAdminAsync(ct));

    [HttpPost("tax-dates")]
    public Task<IActionResult> CreateTaxDate([FromBody] SaveTaxDateRequest request, CancellationToken ct) => SaveTaxDateAsync(null, request, ct);

    [HttpPut("tax-dates/{id:guid}")]
    public Task<IActionResult> UpdateTaxDate(Guid id, [FromBody] SaveTaxDateRequest request, CancellationToken ct) => SaveTaxDateAsync(id, request, ct);

    [HttpDelete("tax-dates/{id:guid}")]
    public async Task<IActionResult> DeleteTaxDate(Guid id, CancellationToken ct) =>
        await taxDates.DeleteAsync(id, ct) ? NoContent() : NotFound();

    private async Task<IActionResult> SaveTaxDateAsync(Guid? id, SaveTaxDateRequest request, CancellationToken ct) =>
        TaxDateService.IsAllowedSource(request.SourceUrl)
            ? OkOrNotFound(await taxDates.SaveAsync(id, request, ct))
            : BadRequest(new { message = "O link da fonte tem de começar por https://." });

    private async Task<IActionResult> SaveAsync(Guid? id, SaveAnnouncementRequest request, CancellationToken ct) =>
        AnnouncementService.IsAllowedLink(request.LinkUrl)
            ? OkOrNotFound(await announcements.SaveAsync(id, request, ct))
            : BadRequest(new { message = "O link tem de começar por https:// ou ser uma página da app, como /goals." });

    private IActionResult OkOrNotFound(object? value) => value == null ? NotFound() : Ok(value);

    private IActionResult ImageResult(byte[]? image)
    {
        if (image == null || ImageUpload.ContentType(image) is not { } contentType) return NotFound();
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(image, contentType);
    }
}
