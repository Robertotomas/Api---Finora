using Finora.Domain.Common;
using Finora.Domain.Enums;

namespace Finora.Domain.Entities;

/// <summary>Lembrete do Calendário. Pertence ao agregado: no Couple, os dois membros veem-no e gerem-no.</summary>
public class CalendarReminder : BaseEntity
{
    public const int MaxTitleLength = 120;
    public const int MaxNotesLength = 500;

    public Guid HouseholdId { get; set; }
    public Household Household { get; set; } = null!;

    public Guid? CreatedByUserId { get; set; }
    public User? CreatedByUser { get; set; }

    public string Title { get; set; } = string.Empty;
    public string? Notes { get; set; }

    /// <summary>Dia do lembrete; nos que se repetem, a primeira vez.</summary>
    public DateOnly Date { get; set; }
    public ReminderRepeat Repeat { get; set; }

    /// <summary>Aviso antecipado, em dias (0 = só no próprio dia). O aviso do próprio dia sai sempre.</summary>
    public int NotifyDaysBefore { get; set; }

    /// <summary>
    /// Há aviso a dar hoje? 0 = é hoje; 1 ou mais = faltam estes dias; null = nada. Dentro do prazo vale qualquer
    /// dia (quem chama garante um só aviso por data), para não se perder se o servidor esteve parado ou se o
    /// lembrete foi criado mais tarde.
    /// </summary>
    public int? NoticeOn(DateOnly today)
    {
        for (var days = 0; days <= NotifyDaysBefore; days++)
            if (OccursOn(today.AddDays(days))) return days;
        return null;
    }

    /// <summary>
    /// Acontece neste dia? Nos meses sem o dia escolhido, passa para o último (31 → 30 em abril; 29 → 28 de
    /// fevereiro). ⚠️ Espelhado no frontend (`reminderOccursOn` em src/types/reminder.ts).
    /// </summary>
    public bool OccursOn(DateOnly day)
    {
        if (day < Date) return false;
        return Repeat switch
        {
            ReminderRepeat.Monthly => day.Day == DayIn(day),
            ReminderRepeat.Annual => day.Month == Date.Month && day.Day == DayIn(day),
            _ => day == Date
        };
    }

    private int DayIn(DateOnly month) => Math.Min(Date.Day, DateTime.DaysInMonth(month.Year, month.Month));
}
