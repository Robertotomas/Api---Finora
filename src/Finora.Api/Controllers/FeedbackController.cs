using System.ComponentModel.DataAnnotations;
using Finora.Api.Extensions;
using Finora.Application.DTOs.Feedback;
using Finora.Application.Interfaces;
using Finora.Domain.Enums;
using Finora.Domain.Localization;
using Finora.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Finora.Api.Controllers;

[ApiController]
[Route("api/feedback")]
[Authorize]
public class FeedbackController(IFeedbackService feedback) : ControllerBase
{
    public class CreateFeedbackForm
    {
        [Required, EnumDataType(typeof(FeedbackType))]
        public FeedbackType? Type { get; set; }
        [Required, MaxLength(4000)]
        public string Message { get; set; } = string.Empty;
        [MaxLength(200)]
        public string? Page { get; set; }
        public IFormFile? Screenshot { get; set; }
    }

    [HttpGet]
    public async Task<IActionResult> Mine(CancellationToken ct) =>
        User.GetUserId() is { } userId ? Ok(await feedback.GetMineAsync(userId, ct)) : Unauthorized();

    [HttpPost]
    [EnableRateLimiting("feedback")]
    [RequestSizeLimit(ImageUpload.MaxBytes + 64 * 1024)]
    public async Task<IActionResult> Create([FromForm] CreateFeedbackForm form, CancellationToken ct)
    {
        if (User.GetUserId() is not { } userId) return Unauthorized();

        byte[]? screenshot = null;
        if (form.Screenshot != null)
        {
            screenshot = await form.Screenshot.ReadImageAsync(ct);
            if (screenshot == null) return BadRequest(new { message = "A imagem tem de ser JPEG ou PNG e ter no máximo 3 MB." });
        }

        var browser = Request.Headers.UserAgent.ToString();
        // Só o caminho da página: os parâmetros podem trazer códigos de convite ou outros segredos.
        var page = form.Page?.Split('?', '#')[0];
        var created = await feedback.CreateAsync(userId, new CreateFeedback(
            form.Type!.Value, form.Message.Trim(), page, browser.Length > 300 ? browser[..300] : browser, Texts.Current, screenshot), ct);

        return created is { } result
            ? Ok(new { ticket = result.Ticket, screenshotSaved = result.ScreenshotSaved })
            : StatusCode(StatusCodes.Status429TooManyRequests, new { message = "Atingiu o máximo de pedidos por hoje. Tente novamente amanhã." });
    }
}
