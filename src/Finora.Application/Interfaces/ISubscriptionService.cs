using Finora.Domain.Enums;

namespace Finora.Application.Interfaces;

public interface ISubscriptionService
{
    Task<SubscriptionPlan?> GetActivePlanAsync(Guid householdId, CancellationToken cancellationToken = default);
    /// <summary>Email a confirmar a desistência (obrigatório: aviso de receção em suporte duradouro). Best-effort.</summary>
    Task SendWithdrawalConfirmationAsync(Guid userId, SubscriptionPlan plan, long amountCents, string currency, CancellationToken cancellationToken = default);

    /// <summary>A faturação (cartão, faturas, cancelar, desistir) é de quem paga; o parceiro convidado não a vê nem mexe.</summary>
    Task<bool> CanManageBillingAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<bool> CanAddAccountAsync(Guid householdId, CancellationToken cancellationToken = default);
    Task<bool> CanAddTransactionAsync(Guid householdId, TransactionType type, int year, int month, CancellationToken cancellationToken = default);
    Task<bool> CanAccessObjectivesAsync(Guid householdId, CancellationToken cancellationToken = default);
    Task<bool> CanAccessMonthlyReportsAsync(Guid householdId, CancellationToken cancellationToken = default);
    Task<bool> CanAccessRecurringAsync(Guid householdId, CancellationToken cancellationToken = default);
    Task<bool> CanAccessAssetsAsync(Guid householdId, CancellationToken cancellationToken = default);
    Task<bool> CanAccessInvestmentsAsync(Guid householdId, CancellationToken cancellationToken = default);
    Task<DateTime?> GetPaidPlanStartDateAsync(Guid householdId, CancellationToken cancellationToken = default);
    /// <summary>Início do primeiro plano pago de sempre deste agregado, mesmo que já tenha terminado.</summary>
    Task<DateTime?> GetFirstPaidPlanStartDateAsync(Guid householdId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reconcile the local active subscription with Stripe's truth (called from the webhook and the post-checkout sync).
    /// Idempotent: re-applying the same Stripe state is a no-op. A non-active status (or Free) cancels the local row.
    /// When a Couple plan ends (or becomes Pro) the invited partner is moved to their own, empty household.
    /// </summary>
    Task SyncStripeSubscriptionAsync(
        Guid householdId,
        SubscriptionPlan plan,
        SubscriptionStatus status,
        string? stripeSubscriptionId,
        CancellationToken cancellationToken = default);

    /// <summary>Couple cancelado no fim do período: avisa o parceiro, com antecedência, de que vai perder o acesso (uma vez).</summary>
    Task WarnCoupleEndingAsync(Guid householdId, string stripeSubscriptionId, DateTime endsAtUtc, CancellationToken cancellationToken = default);

    /// <summary>Free plan with 2+ accounts: whether a primary must be chosen, and the current primary if any.</summary>
    Task<(bool FreeMultiAccount, bool NeedsPrimarySelection, Guid? PrimaryAccountId)> GetFreeMultiAccountStateAsync(
        Guid householdId,
        CancellationToken cancellationToken = default);

    /// <summary>Whether transactions/recurrings/edits may target this account (Free multi-account rules).</summary>
    Task<bool> CanUseAccountForActivityAsync(Guid householdId, Guid accountId, CancellationToken cancellationToken = default);
}

