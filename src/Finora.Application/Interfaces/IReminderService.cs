using Finora.Application.DTOs.Reminders;

namespace Finora.Application.Interfaces;

public interface IReminderService
{
    Task<IReadOnlyList<ReminderDto>> GetAllAsync(Guid householdId, CancellationToken ct = default);

    /// <summary>Null se o agregado já atingiu o máximo de lembretes.</summary>
    Task<ReminderDto?> CreateAsync(Guid householdId, Guid userId, SaveReminderRequest request, CancellationToken ct = default);

    /// <summary>Null se não existir neste agregado.</summary>
    Task<ReminderDto?> UpdateAsync(Guid householdId, Guid id, SaveReminderRequest request, CancellationToken ct = default);

    Task<bool> DeleteAsync(Guid householdId, Guid id, CancellationToken ct = default);
}
