using Finora.Domain.Common;
using Finora.Domain.Enums;

namespace Finora.Domain.Entities;

/// <summary>Data fiscal do Calendário, igual para todos os utilizadores. Gerida no backoffice (/admin/tax-dates).</summary>
public class TaxDate : BaseEntity
{
    public TaxCalendar Calendar { get; set; }

    /// <summary>Nome curto do imposto ("IRS", "IMI"…): cada um pode ser ligado e desligado à parte no Calendário.</summary>
    public string Tax { get; set; } = string.Empty;

    public DateOnly Date { get; set; }
    public string TitlePt { get; set; } = string.Empty;
    public string? TitleEn { get; set; }
    public string? DetailPt { get; set; }
    public string? DetailEn { get; set; }

    /// <summary>Página oficial onde a data foi confirmada (https).</summary>
    public string? SourceUrl { get; set; }
}
