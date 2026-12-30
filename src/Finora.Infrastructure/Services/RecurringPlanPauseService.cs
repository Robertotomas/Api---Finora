using System.Globalization;
using Finora.Application.Interfaces;
using Finora.Domain.Entities;
using Finora.Domain.Enums;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.Infrastructure.Services;

public class RecurringPlanPauseService(
    ApplicationDbContext db,
    ISubscriptionRepository subscriptions,
    INotificationRepository notifications) : IRecurringPlanPauseService
{
    public async Task SyncAsync(Guid householdId, CancellationToken cancellationToken = default)
    {
        // Quase sempre não há nada a mudar: sai sem abrir transação (o gerador passa por todos os agregados).
        if (!await Pending(householdId, await IsFreeAsync(householdId, cancellationToken)).AnyAsync(cancellationToken)) return;

        // O mesmo lock da subscrição: um webhook e o gerador ao mesmo tempo não podem retomar duas vezes.
        await using var own = db.Database.CurrentTransaction == null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({householdId.ToString()}, 0))", cancellationToken);

        var free = await IsFreeAsync(householdId, cancellationToken);
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        // Pode haver cópias antigas em memória (outro caminho leu-as antes do lock).
        foreach (var entry in db.ChangeTracker.Entries<RecurringTransaction>().ToList()) await entry.ReloadAsync(cancellationToken);
        var pending = await Pending(householdId, free).ToListAsync(cancellationToken);

        foreach (var recurring in pending)
        {
            if (free) recurring.PauseAfter(today, now);
            else if (recurring.Resume(today, now) is { } next) db.RecurringTransactions.Add(next);
        }
        await db.SaveChangesAsync(cancellationToken);
        if (free && pending.Count > 0) await NotifyPausedAsync(householdId, today.AddMonths(1), now, cancellationToken);

        if (own != null) await own.CommitAsync(cancellationToken);
    }

    /// <summary>No Free, as que ainda não têm fim; num plano pago, as que estão em pausa.</summary>
    private IQueryable<RecurringTransaction> Pending(Guid householdId, bool free) =>
        db.RecurringTransactions.Where(r => r.HouseholdId == householdId && (free ? r.EndYear == null : r.PausedByPlan));

    private async Task<bool> IsFreeAsync(Guid householdId, CancellationToken ct) =>
        (await subscriptions.GetActiveByHouseholdIdAsync(householdId, ct))?.Plan is null or SubscriptionPlan.Free;

    private async Task NotifyPausedAsync(Guid householdId, DateOnly from, DateTime now, CancellationToken ct)
    {
        var dedupKey = $"recurring-paused:{householdId}:{from:yyyy-MM}";
        if (await notifications.ExistsByDeduplicationKeyAsync(dedupKey, ct)) return;

        var month = CultureInfo.GetCultureInfo("pt-PT").DateTimeFormat.GetMonthName(from.Month);
        await notifications.AddAsync(new Notification
        {
            Id = Guid.NewGuid(),
            HouseholdId = householdId,
            Type = NotificationType.RecurringPaused,
            Message = $"No plano Free, as suas recorrentes ficam em pausa a partir de {month}. Registe esses movimentos à mão ou volte a um plano pago para as retomar.",
            RedirectUrl = "/subscription",
            DeduplicationKey = dedupKey,
            CreatedAt = now
        }, ct);
    }
}
