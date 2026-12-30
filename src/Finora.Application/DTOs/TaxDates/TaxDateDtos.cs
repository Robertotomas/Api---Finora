using System.ComponentModel.DataAnnotations;
using Finora.Domain.Enums;

namespace Finora.Application.DTOs.TaxDates;

/// <summary>Data fiscal já no idioma de quem lê.</summary>
public record TaxDateDto(Guid Id, TaxCalendar Calendar, string Tax, DateOnly Date, string Title, string? Detail, string? SourceUrl);

public record AdminTaxDateDto(
    Guid Id, TaxCalendar Calendar, string Tax, DateOnly Date,
    string TitlePt, string? TitleEn, string? DetailPt, string? DetailEn, string? SourceUrl);

public record SaveTaxDateRequest
{
    [EnumDataType(typeof(TaxCalendar))]
    public TaxCalendar Calendar { get; init; }
    [Required, MaxLength(40)] public string Tax { get; init; } = string.Empty;
    [Required] public DateOnly? Date { get; init; }
    [Required, MaxLength(120)] public string TitlePt { get; init; } = string.Empty;
    [MaxLength(120)] public string? TitleEn { get; init; }
    [MaxLength(300)] public string? DetailPt { get; init; }
    [MaxLength(300)] public string? DetailEn { get; init; }
    [MaxLength(500)] public string? SourceUrl { get; init; }
}
