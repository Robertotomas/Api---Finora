using Finora.Application.DTOs.Reminders;
using Finora.Application.Interfaces;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.Infrastructure.Services;

/// <summary>Lembretes do Calendário. Todas as consultas filtram pelo agregado.</summary>
public class ReminderService(ApplicationDbContext db) : IReminderService
{
    private const int MaxPerHousehold = 500;

    public async Task<IReadOnlyList<ReminderDto>> GetAllAsync(Guid householdId, CancellationToken ct = default) =>
        await db.CalendarReminders.AsNoTracking()
            .Where(r => r.HouseholdId == householdId)
            .OrderBy(r => r.Date).ThenBy(r => r.CreatedAt)
            .Select(r => new ReminderDto(r.Id, r.Title, r.Notes, r.Date, r.Repeat, r.NotifyDaysBefore))
            .ToListAsync(ct);

    public async Task<ReminderDto?> CreateAsync(Guid householdId, Guid userId, SaveReminderRequest request, CancellationToken ct = default)
    {
        if (await db.CalendarReminders.CountAsync(r => r.HouseholdId == householdId, ct) >= MaxPerHousehold)
            return null;

        var reminder = new CalendarReminder
        {
            Id = Guid.NewGuid(),
            HouseholdId = householdId,
            CreatedByUserId = userId,
            CreatedAt = DateTime.UtcNow
        };
        Apply(reminder, request);
        db.CalendarReminders.Add(reminder);
        await db.SaveChangesAsync(ct);
        return ToDto(reminder);
    }

    public async Task<ReminderDto?> UpdateAsync(Guid householdId, Guid id, SaveReminderRequest request, CancellationToken ct = default)
    {
        var reminder = await db.CalendarReminders.FirstOrDefaultAsync(r => r.Id == id && r.HouseholdId == householdId, ct);
        if (reminder == null) return null;

        Apply(reminder, request);
        reminder.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return ToDto(reminder);
    }

    public async Task<bool> DeleteAsync(Guid householdId, Guid id, CancellationToken ct = default) =>
        await db.CalendarReminders.Where(r => r.Id == id && r.HouseholdId == householdId).ExecuteDeleteAsync(ct) > 0;

    private static void Apply(CalendarReminder reminder, SaveReminderRequest request)
    {
        reminder.Title = request.Title.Trim();
        reminder.Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        reminder.Date = request.Date!.Value;
        reminder.Repeat = request.Repeat;
        reminder.NotifyDaysBefore = request.NotifyDaysBefore;
    }

    private static ReminderDto ToDto(CalendarReminder r) => new(r.Id, r.Title, r.Notes, r.Date, r.Repeat, r.NotifyDaysBefore);
}
