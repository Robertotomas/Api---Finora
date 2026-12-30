using Finora.Api.Extensions;
using Finora.Application.DTOs.Reminders;
using Finora.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Finora.Api.Controllers;

/// <summary>Lembretes do Calendário (todos os planos).</summary>
[ApiController]
[Route("api/reminders")]
[Authorize]
public class RemindersController(IReminderService reminders, IHouseholdService households, INotificationGenerationService notifications) : ControllerBase
{
    // O agregado resolve-se SEMPRE pela BD, nunca pelo claim do JWT (pode estar desatualizado).
    private async Task<Guid?> ResolveHouseholdIdAsync(CancellationToken ct) =>
        User.GetUserId() is { } userId ? (await households.GetOrCreateForUserAsync(userId, ct))?.Id : null;

    [HttpGet]
    public async Task<IActionResult> GetAll(CancellationToken ct) =>
        await ResolveHouseholdIdAsync(ct) is { } householdId ? Ok(await reminders.GetAllAsync(householdId, ct)) : NotFound();

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] SaveReminderRequest request, CancellationToken ct)
    {
        if (await ResolveHouseholdIdAsync(ct) is not { } householdId) return NotFound();
        var created = await reminders.CreateAsync(householdId, User.GetUserId()!.Value, request, ct);
        if (created == null) return BadRequest(new { message = "Atingiu o máximo de lembretes. Elimine os que já não precisa." });
        // O gerador só passa de 4 em 4 horas: um lembrete criado à noite para hoje já não seria avisado.
        await notifications.NotifyRemindersNowAsync(householdId, ct);
        return Ok(created);
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] SaveReminderRequest request, CancellationToken ct)
    {
        if (await ResolveHouseholdIdAsync(ct) is not { } householdId) return NotFound();
        if (await reminders.UpdateAsync(householdId, id, request, ct) is not { } updated) return NotFound();
        await notifications.NotifyRemindersNowAsync(householdId, ct);
        return Ok(updated);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        if (await ResolveHouseholdIdAsync(ct) is not { } householdId) return NotFound();
        return await reminders.DeleteAsync(householdId, id, ct) ? NoContent() : NotFound();
    }
}
