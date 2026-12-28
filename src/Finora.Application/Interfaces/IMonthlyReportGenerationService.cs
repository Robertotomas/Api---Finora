using Finora.Application.DTOs.Reports;

namespace Finora.Application.Interfaces;

public interface IMonthlyReportGenerationService
{
    /// <summary>Generates PDF for the given household and calendar month if not already present.</summary>
    Task<Guid?> GenerateForHouseholdMonthAsync(
        Guid householdId,
        Guid actingUserId,
        int year,
        int month,
        CancellationToken cancellationToken = default);

    /// <summary>Regenerates the PDF for an existing report (e.g. after transactions changed).</summary>
    /// <param name="maxRenderWait">Espera máxima pela vez no gerador de PDFs (um de cada vez); null = sem limite.</param>
    /// <exception cref="Finora.Application.Exceptions.ReportRendererBusyException">Se a vez não chegar a tempo.</exception>
    Task<MonthlyReportListItemDto?> RegenerateReportAsync(
        Guid reportId,
        Guid householdId,
        Guid actingUserId,
        TimeSpan? maxRenderWait,
        CancellationToken cancellationToken = default);

    /// <summary>Scheduler entry: generates due reports for Pro/Couple households on day 1 (per user timezone).</summary>
    Task GenerateDueReportsAsync(CancellationToken cancellationToken = default);
}
