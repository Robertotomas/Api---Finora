using System.ComponentModel.DataAnnotations;
using Finora.Domain.Entities;
using Finora.Domain.Enums;

namespace Finora.Application.DTOs.Reminders;

public record ReminderDto(Guid Id, string Title, string? Notes, DateOnly Date, ReminderRepeat Repeat, int NotifyDaysBefore);

public record SaveReminderRequest
{
    [Required(ErrorMessage = "Indique o título do lembrete.")]
    [MaxLength(CalendarReminder.MaxTitleLength)]
    public string Title { get; init; } = string.Empty;

    [MaxLength(CalendarReminder.MaxNotesLength)]
    public string? Notes { get; init; }

    [Required(ErrorMessage = "A data do lembrete é obrigatória.")]
    public DateOnly? Date { get; init; }

    [EnumDataType(typeof(ReminderRepeat))]
    public ReminderRepeat Repeat { get; init; }

    /// <summary>Aviso antecipado, em dias (0 = só no próprio dia).</summary>
    [AllowedValues(0, 1, 3, 7)]
    public int NotifyDaysBefore { get; init; }
}
