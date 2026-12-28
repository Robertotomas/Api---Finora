using Finora.Domain.Enums;

namespace Finora.Application.Interfaces;

/// <summary>
/// Server-side Stripe billing. The client only ever picks (plan, interval); the price is resolved here from
/// configured amounts, so it can never be tampered with from the browser.
/// </summary>
public interface IStripeService
{
    /// <summary>Create a hosted Checkout session for a paid plan and return its URL (front-end redirects to it).</summary>
    Task<string> CreateCheckoutUrlAsync(Guid householdId, SubscriptionPlan plan, BillingInterval interval, CancellationToken cancellationToken = default);

    /// <summary>Create a Customer Portal session and return its URL (manage/cancel subscription).</summary>
    Task<string> CreatePortalUrlAsync(Guid householdId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Verify and process a raw webhook payload. Returns false when the signature or payload is invalid (→ 400);
    /// processing failures throw (→ 500, so Stripe retries). The event is only a trigger: the plan is re-read from Stripe.
    /// </summary>
    Task<bool> HandleWebhookAsync(string json, string signatureHeader, CancellationToken cancellationToken = default);

    /// <summary>
    /// Read the household's current subscription straight from Stripe and reconcile the local plan with it.
    /// Authoritative — used when the user returns from Checkout (does not rely on the webhook).
    /// </summary>
    Task SyncFromStripeAsync(Guid householdId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cancela já no Stripe as subscrições do agregado e devolve ao cartão a parte paga e não usada. Chamar ANTES
    /// de apagar o agregado (aceitar convite de casal), senão o Stripe continuava a cobrar um plano sem dono.
    /// Lança se o Stripe falhar, para quem chama abortar; repetir é seguro (não reembolsa duas vezes).
    /// </summary>
    Task CancelWithUnusedRefundAsync(Guid householdId, CancellationToken cancellationToken = default);

    /// <summary>Direito de livre resolução (14 dias) da subscrição atual; null se não houver ou o prazo já passou.</summary>
    Task<WithdrawalOffer?> GetWithdrawalOfferAsync(Guid householdId, CancellationToken cancellationToken = default);

    /// <summary>Desiste da subscrição dentro dos 14 dias: devolve tudo o que foi pago e cancela já. Null se já não é possível.</summary>
    Task<WithdrawalOffer?> WithdrawAsync(Guid householdId, CancellationToken cancellationToken = default);
}

/// <param name="Deadline">Último dia para desistir.</param>
/// <param name="AmountCents">Valor pago, a devolver por inteiro.</param>
public record WithdrawalOffer(DateOnly Deadline, long AmountCents, string Currency, SubscriptionPlan Plan);
