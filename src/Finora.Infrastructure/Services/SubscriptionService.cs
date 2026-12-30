using Finora.Application.Interfaces;
using Finora.Application.Options;
using Finora.Domain.Entities;
using Finora.Domain.Enums;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Finora.Infrastructure.Services;

public class SubscriptionService : ISubscriptionService
{
    private readonly ISubscriptionRepository _subscriptionRepository;
    private readonly IHouseholdRepository _householdRepository;
    private readonly IAccountRepository _accountRepository;
    private readonly ITransactionRepository _transactionRepository;
    private readonly IRecurringTransactionRepository _recurringTransactionRepository;
    private readonly INotificationRepository _notificationRepository;
    private readonly IRecurringPlanPauseService _recurringPause;
    private readonly IEmailService _emailService;
    private readonly AppOptions _appOptions;
    private readonly ILogger<SubscriptionService> _logger;
    private readonly ApplicationDbContext _db;

    public SubscriptionService(
        ISubscriptionRepository subscriptionRepository,
        IHouseholdRepository householdRepository,
        IAccountRepository accountRepository,
        ITransactionRepository transactionRepository,
        IRecurringTransactionRepository recurringTransactionRepository,
        INotificationRepository notificationRepository,
        IRecurringPlanPauseService recurringPause,
        IEmailService emailService,
        IOptions<AppOptions> appOptions,
        ILogger<SubscriptionService> logger,
        ApplicationDbContext db)
    {
        _subscriptionRepository = subscriptionRepository;
        _householdRepository = householdRepository;
        _accountRepository = accountRepository;
        _transactionRepository = transactionRepository;
        _recurringTransactionRepository = recurringTransactionRepository;
        _notificationRepository = notificationRepository;
        _recurringPause = recurringPause;
        _emailService = emailService;
        _appOptions = appOptions.Value;
        _logger = logger;
        _db = db;
    }

    public async Task<SubscriptionPlan?> GetActivePlanAsync(Guid householdId, CancellationToken cancellationToken = default)
    {
        // O plano vem SÓ de uma subscrição ativa (criada pelo Stripe). Sem linha ativa = Free.
        // Já não há fallback "HouseholdType.Couple ⇒ Couple": o tipo era alterável pelo cliente e dava
        // o plano Couple sem pagar (auditoria de segurança, dez/2026).
        var active = await _subscriptionRepository.GetActiveByHouseholdIdAsync(householdId, cancellationToken);
        return active?.Plan ?? SubscriptionPlan.Free;
    }

    public async Task SendWithdrawalConfirmationAsync(Guid userId, SubscriptionPlan plan, long amountCents, string currency, CancellationToken cancellationToken = default)
    {
        try
        {
            var user = await _db.Users.AsNoTracking().FirstAsync(u => u.Id == userId, cancellationToken);
            await _emailService.SendWithdrawalConfirmationAsync(
                user.Email, plan.ToString(), amountCents / 100m, currency.ToUpperInvariant(), user.Language, cancellationToken);
        }
        catch (Exception ex)
        {
            // O reembolso já foi feito; a falha do email não o pode desfazer nem parecer um erro.
            _logger.LogError(ex, "Falha ao enviar a confirmação de desistência ao utilizador {UserId}", userId);
        }
    }

    public async Task<bool> CanManageBillingAsync(Guid userId, CancellationToken cancellationToken = default) =>
        !await _db.Users.AnyAsync(u => u.Id == userId && u.IsCoupleGuest, cancellationToken);

    public async Task<bool> CanAddAccountAsync(Guid householdId, CancellationToken cancellationToken = default)
    {
        var plan = await GetActivePlanAsync(householdId, cancellationToken);
        if (plan != SubscriptionPlan.Free) return true;

        var accounts = await _accountRepository.GetByHouseholdIdAsync(householdId, cancellationToken);
        return accounts.Count < 1;
    }

    public async Task<bool> CanAddTransactionAsync(
        Guid householdId,
        TransactionType type,
        int year,
        int month,
        CancellationToken cancellationToken = default)
    {
        var plan = await GetActivePlanAsync(householdId, cancellationToken);
        if (plan != SubscriptionPlan.Free) return true;

        var (_, needsPrimary, _) = await GetFreeMultiAccountStateAsync(householdId, cancellationToken);
        if (needsPrimary)
            return false;

        var from = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        var to = from.AddMonths(1).AddTicks(-1);

        var transactions = await _transactionRepository.GetByHouseholdAsync(householdId, null, from, to, cancellationToken: cancellationToken);
        var recurring = await _recurringTransactionRepository.GetActiveForMonthAsync(householdId, year, month, cancellationToken);
        var count = transactions.Count(t => t.Type == type) + recurring.Count(t => t.Type == type);

        return type switch
        {
            TransactionType.Income => count < 1,
            TransactionType.Expense => count < 5,
            _ => true
        };
    }

    public async Task<bool> CanAccessObjectivesAsync(Guid householdId, CancellationToken cancellationToken = default)
    {
        var plan = await GetActivePlanAsync(householdId, cancellationToken);
        return plan != SubscriptionPlan.Free;
    }

    public Task<bool> CanAccessMonthlyReportsAsync(Guid householdId, CancellationToken cancellationToken = default)
        => CanAccessObjectivesAsync(householdId, cancellationToken);

    public async Task<bool> CanAccessRecurringAsync(Guid householdId, CancellationToken cancellationToken = default)
    {
        var plan = await GetActivePlanAsync(householdId, cancellationToken);
        return plan != SubscriptionPlan.Free;
    }

    public async Task<bool> CanAccessAssetsAsync(Guid householdId, CancellationToken cancellationToken = default)
    {
        var plan = await GetActivePlanAsync(householdId, cancellationToken);
        return plan != SubscriptionPlan.Free;
    }

    public async Task<bool> CanAccessInvestmentsAsync(Guid householdId, CancellationToken cancellationToken = default)
    {
        var plan = await GetActivePlanAsync(householdId, cancellationToken);
        return plan != SubscriptionPlan.Free;
    }

    public async Task<DateTime?> GetPaidPlanStartDateAsync(Guid householdId, CancellationToken cancellationToken = default)
    {
        var active = await _subscriptionRepository.GetActiveByHouseholdIdAsync(householdId, cancellationToken);
        if (active == null || active.Plan == SubscriptionPlan.Free)
            return null;
        return active.StartedAt;
    }

    public Task<DateTime?> GetFirstPaidPlanStartDateAsync(Guid householdId, CancellationToken cancellationToken = default) =>
        _subscriptionRepository.GetFirstPaidStartAsync(householdId, cancellationToken);

    public async Task SyncStripeSubscriptionAsync(
        Guid householdId,
        SubscriptionPlan plan,
        SubscriptionStatus status,
        string? stripeSubscriptionId,
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;

        // Webhooks e /sync chegam ao mesmo tempo ao concluir um pagamento. O lock por agregado (na BD, serve
        // para várias instâncias) evita duas linhas ativas — a que sobrasse mantinha o plano depois de cancelar.
        await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({householdId.ToString()}, 0))", cancellationToken);

        var active = await _subscriptionRepository.GetActiveByHouseholdIdAsync(householdId, cancellationToken);

        // Cancellation / downgrade to Free: close the active row (absence of active = Free).
        if (plan == SubscriptionPlan.Free || status != SubscriptionStatus.Active)
        {
            if (active != null)
            {
                await CancelActiveRowsAsync(householdId, exceptId: null, now, cancellationToken);

                if (active.Plan != SubscriptionPlan.Free)
                    await NotifyPaidPlanCancelledAsync(householdId, active, now, cancellationToken);
                if (active.Plan == SubscriptionPlan.Couple)
                    await SeparatePartnerAsync(householdId, now, cancellationToken);
                await _recurringPause.SyncAsync(householdId, cancellationToken);
            }
            await tx.CommitAsync(cancellationToken);
            return;
        }

        // Same plan already active: just refresh the Stripe id/status (idempotent re-sync).
        if (active != null && active.Plan == plan)
        {
            await _db.Subscriptions
                .Where(s => s.Id == active.Id)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Status, SubscriptionStatus.Active)
                    .SetProperty(x => x.StripeSubscriptionId, stripeSubscriptionId)
                    .SetProperty(x => x.UpdatedAt, now), cancellationToken);
            await CancelActiveRowsAsync(householdId, exceptId: active.Id, now, cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return;
        }

        // New (or different) paid plan: cancel any previous active row and create a fresh one.
        await CancelActiveRowsAsync(householdId, exceptId: null, now, cancellationToken);

        await _subscriptionRepository.CreateAsync(new Subscription
        {
            Id = Guid.NewGuid(),
            HouseholdId = householdId,
            Plan = plan,
            Status = SubscriptionStatus.Active,
            StartedAt = now,
            ExpiresAt = null,
            StripeSubscriptionId = stripeSubscriptionId,
            CreatedAt = now
        }, cancellationToken);
        if (active?.Plan == SubscriptionPlan.Couple)
            await SeparatePartnerAsync(householdId, now, cancellationToken);
        await _recurringPause.SyncAsync(householdId, cancellationToken);
        await tx.CommitAsync(cancellationToken);

        // Confirmation email — only fires here, when the plan actually becomes a new paid plan
        // (idempotent re-syncs of the same plan return earlier without reaching this branch).
        await SendSubscriptionConfirmationAsync(householdId, plan, cancellationToken);
    }

    /// <summary>
    /// O Couple terminou (cancelado, por pagar ou trocado por Pro): partilhar um agregado é o que esse plano paga,
    /// por isso o parceiro convidado passa para um agregado próprio e vazio, em Free. O histórico fica com quem
    /// paga — igual a quando o convidado sai por iniciativa própria.
    /// </summary>
    private async Task SeparatePartnerAsync(Guid householdId, DateTime now, CancellationToken cancellationToken)
    {
        await _db.CoupleInvitations
            .Where(i => i.InviterHouseholdId == householdId && i.Status == CoupleInvitationStatus.Pending)
            .ExecuteUpdateAsync(x => x
                .SetProperty(i => i.Status, CoupleInvitationStatus.Revoked)
                .SetProperty(i => i.UpdatedAt, now), cancellationToken);

        var household = await _db.Households.FirstOrDefaultAsync(h => h.Id == householdId, cancellationToken);
        if (household == null) return;
        household.Type = HouseholdType.Individual;
        household.UpdatedAt = now;

        var members = await _db.Users
            .Where(u => u.HouseholdId == householdId)
            .OrderBy(u => u.IsCoupleGuest).ThenBy(u => u.CreatedAt)
            .ToListAsync(cancellationToken);
        if (members.Count >= 2)
        {
            var payer = members[0];
            foreach (var partner in members.Skip(1))
            {
                var own = new Household { Id = Guid.NewGuid(), Type = HouseholdType.Individual, CreatedAt = now };
                _db.Households.Add(own);
                partner.HouseholdId = own.Id;
                partner.IsCoupleGuest = false;
                partner.UpdatedAt = now;

                AddCoupleNotice(own.Id, partner.Id, $"O plano Couple terminou. Tem agora um agregado só seu, no plano Free; o histórico partilhado ficou com {payer.FirstName}.", $"couple-ended:{partner.Id}:{now.Ticks}", now);
                AddCoupleNotice(householdId, payer.Id, $"O plano Couple terminou e {partner.FirstName} deixou de ter acesso a este agregado.", $"couple-ended:{payer.Id}:{now.Ticks}", now);
            }
        }
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task WarnCoupleEndingAsync(Guid householdId, string stripeSubscriptionId, DateTime endsAtUtc, CancellationToken cancellationToken = default)
    {
        var partner = await _db.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.HouseholdId == householdId && u.IsCoupleGuest, cancellationToken);
        if (partner == null) return;

        var dedupKey = $"couple-ending:{stripeSubscriptionId}:{endsAtUtc:yyyyMMdd}";
        if (await _notificationRepository.ExistsByDeduplicationKeyAsync(dedupKey, cancellationToken)) return;

        AddCoupleNotice(householdId, partner.Id, $"O plano Couple termina a {endsAtUtc:dd/MM/yyyy}. Nesse dia deixa de ter acesso a este agregado e passa a ter um só seu, no plano Free.", dedupKey, DateTime.UtcNow);
        await _db.SaveChangesAsync(cancellationToken);
    }

    private void AddCoupleNotice(Guid householdId, Guid userId, string message, string dedupKey, DateTime now) =>
        _db.Notifications.Add(new Notification
        {
            Id = Guid.NewGuid(),
            HouseholdId = householdId,
            UserId = userId,
            Type = NotificationType.SubscriptionExpired,
            Message = message,
            RedirectUrl = "/household",
            DeduplicationKey = dedupKey,
            CreatedAt = now
        });

    private Task CancelActiveRowsAsync(Guid householdId, Guid? exceptId, DateTime now, CancellationToken cancellationToken) =>
        _db.Subscriptions
            .Where(s => s.HouseholdId == householdId && s.Status == SubscriptionStatus.Active && s.Id != exceptId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, SubscriptionStatus.Cancelled)
                .SetProperty(x => x.UpdatedAt, now), cancellationToken);

    private async Task SendSubscriptionConfirmationAsync(Guid householdId, SubscriptionPlan plan, CancellationToken cancellationToken)
    {
        try
        {
            var user = await _db.Users
                .AsNoTracking()
                .Where(u => u.HouseholdId == householdId)
                .OrderBy(u => u.IsCoupleGuest).ThenBy(u => u.CreatedAt) // quem paga é quem convidou
                .Select(u => new { u.Email, u.Language })
                .FirstOrDefaultAsync(cancellationToken);

            if (string.IsNullOrWhiteSpace(user?.Email))
                return;

            var manageUrl = $"{_appOptions.PublicBaseUrl.TrimEnd('/')}/subscription";
            await _emailService.SendSubscriptionConfirmationAsync(user.Email, plan.ToString(), manageUrl, user.Language, cancellationToken);
        }
        catch (Exception ex)
        {
            // Best-effort: a mail failure must never break webhook/sync processing.
            _logger.LogWarning(ex, "Falha ao enviar email de confirmação de subscrição para o agregado {HouseholdId}", householdId);
        }
    }

    private async Task NotifyPaidPlanCancelledAsync(Guid householdId, Subscription previous, DateTime now, CancellationToken cancellationToken)
    {
        var dedupKey = $"sub-expired:{householdId}:{previous.Id}";
        if (await _notificationRepository.ExistsByDeduplicationKeyAsync(dedupKey, cancellationToken))
            return;

        await _notificationRepository.AddAsync(new Notification
        {
            Id = Guid.NewGuid(),
            HouseholdId = householdId,
            Type = NotificationType.SubscriptionExpired,
            Message = "A sua subscrição foi cancelada. Renove para manter o acesso completo.",
            RedirectUrl = "/subscription",
            DeduplicationKey = dedupKey,
            CreatedAt = now
        }, cancellationToken);
    }

    public async Task<(bool FreeMultiAccount, bool NeedsPrimarySelection, Guid? PrimaryAccountId)> GetFreeMultiAccountStateAsync(
        Guid householdId,
        CancellationToken cancellationToken = default)
    {
        var plan = await GetActivePlanAsync(householdId, cancellationToken);
        if (plan != SubscriptionPlan.Free)
            return (false, false, null);

        var accounts = await _accountRepository.GetByHouseholdIdAsync(householdId, cancellationToken);
        if (accounts.Count <= 1)
            return (false, false, accounts.Count == 1 ? accounts[0].Id : null);

        var household = await _householdRepository.GetByIdAsync(householdId, cancellationToken);
        if (household == null)
            return (true, true, null);

        var pid = household.PrimaryAccountId;
        if (!pid.HasValue)
            return (true, true, null);

        if (accounts.All(a => a.Id != pid.Value))
            return (true, true, null);

        return (true, false, pid);
    }

    public async Task<bool> CanUseAccountForActivityAsync(Guid householdId, Guid accountId, CancellationToken cancellationToken = default)
    {
        var (freeMulti, needsPrimary, primaryId) = await GetFreeMultiAccountStateAsync(householdId, cancellationToken);
        if (!freeMulti)
            return true;
        if (needsPrimary)
            return false;
        return accountId == primaryId!.Value;
    }
}

