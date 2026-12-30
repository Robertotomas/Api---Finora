using Finora.Api.Extensions;
using Finora.Application.DTOs.Reports;
using Finora.Application.Exceptions;
using Finora.Application.Interfaces;
using Finora.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Finora.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class ReportsController : ControllerBase
{
    private readonly IMonthlyReportRepository _monthlyReportRepository;
    private readonly IMonthlyReportGenerationService _generationService;
    private readonly IHouseholdService _householdService;
    private readonly ISubscriptionService _subscriptionService;
    private readonly IFileStorageService _fileStorage;
    private readonly IHostEnvironment _hostEnvironment;

    public ReportsController(
        IMonthlyReportRepository monthlyReportRepository,
        IMonthlyReportGenerationService generationService,
        IHouseholdService householdService,
        ISubscriptionService subscriptionService,
        IFileStorageService fileStorage,
        IHostEnvironment hostEnvironment)
    {
        _monthlyReportRepository = monthlyReportRepository;
        _generationService = generationService;
        _householdService = householdService;
        _subscriptionService = subscriptionService;
        _fileStorage = fileStorage;
        _hostEnvironment = hostEnvironment;
    }

    private Guid? UserId => User.GetUserId();

    private async Task<Guid?> ResolveHouseholdIdAsync(CancellationToken cancellationToken)
    {
        if (UserId is not { } userId)
            return null;
        var household = await _householdService.GetOrCreateForUserAsync(userId, cancellationToken);
        return household?.Id;
    }

    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<MonthlyReportListItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyList<MonthlyReportListItemDto>>> List(
        [FromQuery] int? year,
        [FromQuery] int? month,
        CancellationToken cancellationToken)
    {
        var householdId = await ResolveHouseholdIdAsync(cancellationToken);
        if (householdId == null)
            return NotFound();

        if (!await _subscriptionService.CanAccessMonthlyReportsAsync(householdId.Value, cancellationToken))
            return Forbid();

        var rows = await _monthlyReportRepository.ListByHouseholdAsync(householdId.Value, year, month, cancellationToken);
        var dtos = rows.Select(r => new MonthlyReportListItemDto
        {
            Id = r.Id,
            Year = r.Year,
            Month = r.Month,
            GeneratedAt = r.GeneratedAt,
            FileSizeBytes = r.FileSizeBytes
        }).ToList();

        return Ok(dtos);
    }

    [HttpGet("{id:guid}/download")]
    [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Download(Guid id, CancellationToken cancellationToken)
    {
        var householdId = await ResolveHouseholdIdAsync(cancellationToken);
        if (householdId == null)
            return NotFound();

        if (!await _subscriptionService.CanAccessMonthlyReportsAsync(householdId.Value, cancellationToken))
            return Forbid();

        var report = await _monthlyReportRepository.GetByIdAsync(id, cancellationToken);
        if (report == null || report.HouseholdId != householdId.Value)
            return NotFound();

        var pdfBytes = await _fileStorage.DownloadAsync(report.FileRelativePath, cancellationToken);
        if (pdfBytes == null)
            return NotFound();

        var fileName = report.Month == MonthlyReport.WholeYear
            ? $"finora-relatorio-{report.Year}.pdf"
            : $"finora-relatorio-{report.Year}-{report.Month:00}.pdf";
        return File(pdfBytes, "application/pdf", fileName);
    }

    /// <summary>Quanto um pedido espera pela sua vez no gerador de PDFs (um de cada vez no servidor).</summary>
    private static readonly TimeSpan MaxRenderWait = TimeSpan.FromSeconds(45);

    [HttpPost("{id:guid}/refresh")]
    [EnableRateLimiting("reports")]
    [ProducesResponseType(typeof(MonthlyReportListItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<MonthlyReportListItemDto>> Refresh(Guid id, CancellationToken cancellationToken)
    {
        if (UserId is not { } userId)
            return Unauthorized();

        var householdId = await ResolveHouseholdIdAsync(cancellationToken);
        if (householdId == null)
            return NotFound();

        if (!await _subscriptionService.CanAccessMonthlyReportsAsync(householdId.Value, cancellationToken))
            return Forbid();

        try
        {
            var dto = await _generationService.RegenerateReportAsync(id, householdId.Value, userId, MaxRenderWait, cancellationToken);
            return dto == null ? NotFound() : Ok(dto);
        }
        catch (ReportRendererBusyException ex)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { code = "REPORTS_BUSY", message = ex.Message });
        }
    }

    /// <summary>Debug: generate PDF for a month, or for the whole year with month=0 (Development only).</summary>
    [HttpPost("generate")]
    [EnableRateLimiting("reports")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GenerateDebug(
        [FromQuery] int year,
        [FromQuery] int month,
        CancellationToken cancellationToken)
    {
        if (!_hostEnvironment.IsDevelopment())
            return NotFound();

        if (UserId is not { } userId)
            return Unauthorized();

        var householdId = await ResolveHouseholdIdAsync(cancellationToken);
        if (householdId == null)
            return NotFound();

        if (!await _subscriptionService.CanAccessMonthlyReportsAsync(householdId.Value, cancellationToken))
            return Forbid();

        var id = await _generationService.GenerateForHouseholdMonthAsync(householdId.Value, userId, year, month, cancellationToken);
        if (id == null)
            return BadRequest(new { message = "Não foi possível gerar o relatório." });

        return Ok(new { id });
    }
}
