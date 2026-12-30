using Finora.Domain.Common;

namespace Finora.Domain.Entities;

public class MonthlyReport : BaseEntity
{
    /// <summary>Valor de <see cref="Month"/> que identifica o relatório do ano inteiro.</summary>
    public const int WholeYear = 0;

    public Guid HouseholdId { get; set; }
    public Household Household { get; set; } = null!;

    /// <summary>Calendar year of the period covered (e.g. March 2025 → Year=2025, Month=3).</summary>
    public int Year { get; set; }

    /// <summary>1-12, ou <see cref="WholeYear"/> no relatório anual.</summary>
    public int Month { get; set; }

    /// <summary>When the PDF was successfully produced.</summary>
    public DateTime GeneratedAt { get; set; }

    /// <summary>Path relative to the uploads root (e.g. reports/{householdId}/2025-03.pdf).</summary>
    public string FileRelativePath { get; set; } = string.Empty;

    public long? FileSizeBytes { get; set; }

    /// <summary>
    /// Version of the HTML/PDF template used to render this report. When the layout changes,
    /// <c>MonthlyReportGenerationService.CurrentTemplateVersion</c> is bumped and the background
    /// generator re-renders any report whose stored version is lower. 0 = legacy (pre-versioning).
    /// </summary>
    public int TemplateVersion { get; set; }
}
