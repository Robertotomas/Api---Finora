using System.Collections.Concurrent;
using Finora.Application.Interfaces;
using Finora.Application.Options;
using Finora.Domain.Entities;
using Finora.Domain.Enums;
using Finora.Domain.Localization;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Stripe;
using StripeSubscription = Stripe.Subscription;

namespace Finora.Infrastructure.Services;

public class StripeService : IStripeService
{
    private readonly StripeOptions _options;
    private readonly AppOptions _appOptions;
    private readonly ApplicationDbContext _db;
    private readonly ISubscriptionService _subscriptionService;
    private readonly ILogger<StripeService> _logger;

    // Resolved Stripe ids are stable per process; cache to avoid hitting the API on every checkout.
    private static readonly ConcurrentDictionary<string, string> PriceCache = new();
    private static readonly ConcurrentDictionary<string, string> ProductCache = new();

    public StripeService(
        IOptions<StripeOptions> options,
        IOptions<AppOptions> appOptions,
        ApplicationDbContext db,
        ISubscriptionService subscriptionService,
        ILogger<StripeService> logger)
    {
        _options = options.Value;
        _appOptions = appOptions.Value;
        _db = db;
        _subscriptionService = subscriptionService;
        _logger = logger;

        if (!string.IsNullOrWhiteSpace(_options.SecretKey))
            StripeConfiguration.ApiKey = _options.SecretKey;
    }

    public async Task<string> CreateCheckoutUrlAsync(Guid householdId, SubscriptionPlan plan, BillingInterval interval, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        using var _ = await LockAsync(householdId, cancellationToken);
        var customerId = await EnsureCustomerAsync(householdId, cancellationToken);
        var priceId = await ResolvePriceIdAsync(plan, interval, cancellationToken);
        var appBase = _appOptions.PublicBaseUrl.TrimEnd('/');

        // Já paga (ex.: Pro → Couple, ou mensal → anual)? Nunca abrir um Checkout novo (criava uma 2.ª
        // subscrição e a 1.ª continuava a cobrar) e nunca mudar o preço "às escondidas": abre a página de
        // CONFIRMAÇÃO do Stripe (Customer Portal, fluxo subscription_update_confirm), que mostra o plano
        // novo e o valor proporcional a pagar hoje. Só muda depois de o utilizador confirmar lá; o plano
        // local é atualizado pelo webhook customer.subscription.updated (+ sync no regresso).
        // Fecha também páginas de pagamento esquecidas noutro separador: pagar em duas dava duas subscrições.
        await ExpireOpenCheckoutsAsync(customerId, cancellationToken);
        var existing = StripeSubscriptionRules.PickLive(await ListSubscriptionsAsync(customerId, cancellationToken));
        if (existing != null)
            return await CreatePlanChangeConfirmUrlAsync(existing, customerId, priceId, appBase, cancellationToken);

        var options = new Stripe.Checkout.SessionCreateOptions
        {
            Mode = "subscription",
            Customer = customerId,
            ClientReferenceId = householdId.ToString(),
            AllowPromotionCodes = true,
            Locale = Texts.Current, // o cliente vê o pagamento no idioma da app
            LineItems = new List<Stripe.Checkout.SessionLineItemOptions>
            {
                new() { Price = priceId, Quantity = 1 }
            },
            SubscriptionData = new Stripe.Checkout.SessionSubscriptionDataOptions
            {
                Metadata = new Dictionary<string, string> { ["householdId"] = householdId.ToString() }
            },
            Metadata = new Dictionary<string, string> { ["householdId"] = householdId.ToString() },
            SuccessUrl = $"{appBase}/subscription?checkout=success&session_id={{CHECKOUT_SESSION_ID}}",
            CancelUrl = $"{appBase}/subscription?checkout=cancel"
        };

        var session = await new Stripe.Checkout.SessionService().CreateAsync(options, null, cancellationToken);
        return session.Url;
    }

    public async Task<string> CreatePortalUrlAsync(Guid householdId, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        using var _ = await LockAsync(householdId, cancellationToken);
        var customerId = await EnsureCustomerAsync(householdId, cancellationToken);
        var appBase = _appOptions.PublicBaseUrl.TrimEnd('/');

        var session = await new Stripe.BillingPortal.SessionService().CreateAsync(
            new Stripe.BillingPortal.SessionCreateOptions
            {
                Customer = customerId,
                Locale = Texts.Current,
                ReturnUrl = $"{appBase}/subscription"
            }, null, cancellationToken);

        return session.Url;
    }

    public async Task<bool> HandleWebhookAsync(string json, string signatureHeader, CancellationToken cancellationToken = default)
    {
        // Sem segredo NUNCA se aceita um evento: um HMAC com chave vazia seria falsificável por qualquer pessoa.
        if (string.IsNullOrWhiteSpace(_options.WebhookSecret))
            throw new InvalidOperationException("Stripe:WebhookSecret em falta — webhook recusado.");
        EnsureConfigured();

        Event stripeEvent;
        try
        {
            stripeEvent = EventUtility.ConstructEvent(
                json, signatureHeader, _options.WebhookSecret, throwOnApiVersionMismatch: false);
        }
        catch (Exception ex) when (ex is StripeException or Newtonsoft.Json.JsonException)
        {
            _logger.LogWarning("Stripe webhook rejected: {Reason}", ex.Message);
            return false;
        }

        if (stripeEvent.Type.StartsWith("customer.subscription.", StringComparison.Ordinal)
            && stripeEvent.Data.Object is StripeSubscription { CustomerId: { Length: > 0 } customerId })
        {
            // O evento serve só de aviso: o Stripe não garante a ordem de entrega e pode repetir eventos
            // antigos. O estado é sempre relido da API (ver ReconcileAsync).
            var householdId = await _db.Households
                .AsNoTracking()
                .Where(h => h.StripeCustomerId == customerId)
                .Select(h => (Guid?)h.Id)
                .FirstOrDefaultAsync(cancellationToken);

            if (householdId == null)
                await ReportOrphanCustomerAsync(stripeEvent.Id, customerId, cancellationToken);
            else
                await ReconcileAsync(householdId.Value, customerId, cancellationToken);
        }

        return true;
    }

    public async Task SyncFromStripeAsync(Guid householdId, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        var customerId = await GetCustomerIdAsync(householdId, cancellationToken);
        if (customerId == null)
            return; // no Stripe customer yet → nothing to reconcile

        await ReconcileAsync(householdId, customerId, cancellationToken);
    }

    public async Task CancelWithUnusedRefundAsync(Guid householdId, CancellationToken cancellationToken = default)
    {
        var customerId = await GetCustomerIdAsync(householdId, cancellationToken);
        if (customerId == null)
            return; // nunca passou pelo Stripe → nada a cobrar

        EnsureConfigured();
        using var _ = await LockAsync(householdId, cancellationToken);

        // Uma página de pagamento ainda aberta criaria uma subscrição depois do cancelamento.
        await ExpireOpenCheckoutsAsync(customerId, cancellationToken);

        foreach (var sub in await ListSubscriptionsAsync(customerId, cancellationToken))
        {
            // Reembolsar primeiro: se o cancelamento falhar a seguir, repetir não reembolsa outra vez.
            // Só com o período pago ("active"): em past_due não há nada por usar que tenha sido pago.
            if (sub.Status == "active")
            {
                await RefundAsync(sub, await UnusedAmountAsync(sub, cancellationToken), "joined_couple", cancellationToken);
                // O crédito do cliente já foi incluído no reembolso.
                var balance = await GetBalanceAsync(customerId, cancellationToken);
                await AdjustCreditAsync(sub, Math.Max(0, -balance), "joined_couple", cancellationToken);
            }
            await CancelNowAsync(sub, cancellationToken);
        }
    }

    public async Task<WithdrawalOffer?> GetWithdrawalOfferAsync(Guid householdId, CancellationToken cancellationToken = default)
    {
        var customerId = await GetCustomerIdAsync(householdId, cancellationToken);
        if (customerId == null) return null;
        EnsureConfigured();
        return (await FindWithdrawableAsync(customerId, cancellationToken))?.Offer;
    }

    public async Task<WithdrawalOffer?> WithdrawAsync(Guid householdId, CancellationToken cancellationToken = default)
    {
        var customerId = await GetCustomerIdAsync(householdId, cancellationToken);
        if (customerId == null) return null;
        EnsureConfigured();

        using (await LockAsync(householdId, cancellationToken))
        {
            if (await FindWithdrawableAsync(customerId, cancellationToken) is not { } found) return null;

            await RefundAsync(found.Subscription, long.MaxValue, "withdrawal", cancellationToken);
            await UndoCreditAsync(found.Subscription, cancellationToken);
            await CancelNowAsync(found.Subscription, cancellationToken);
            await ReconcileLockedAsync(householdId, customerId, cancellationToken);
            return found.Offer;
        }
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    // Serializa as operações de faturação do mesmo agregado (duplo clique, webhook + regresso do Checkout),
    // para não criar dois clientes ou duas subscrições. Número fixo de trincos: não cresce com os agregados.
    private static readonly SemaphoreSlim[] BillingLocks =
        Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private static async Task<IDisposable> LockAsync(Guid householdId, CancellationToken cancellationToken)
    {
        var gate = BillingLocks[(householdId.GetHashCode() & int.MaxValue) % BillingLocks.Length];
        await gate.WaitAsync(cancellationToken);
        return new Releaser(gate);
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }

    /// <summary>
    /// Põe o plano local igual ao que o Stripe diz AGORA. É o único sítio que decide o plano a partir do
    /// Stripe (webhook e /sync): com regras diferentes, um pagamento em atraso era pago num e Free no outro.
    /// </summary>
    private async Task ReconcileAsync(Guid householdId, string customerId, CancellationToken cancellationToken)
    {
        using var _ = await LockAsync(householdId, cancellationToken);
        // O cliente pode ter mudado de agregado (saída do casal) enquanto se esperava pela vez.
        if (await GetCustomerIdAsync(householdId, cancellationToken) == customerId)
            await ReconcileLockedAsync(householdId, customerId, cancellationToken);
    }

    private async Task ReconcileLockedAsync(Guid householdId, string customerId, CancellationToken cancellationToken)
    {
        var live = StripeSubscriptionRules.PickLive(await ListSubscriptionsAsync(customerId, cancellationToken));
        if (live == null)
        {
            await _subscriptionService.SyncStripeSubscriptionAsync(
                householdId, SubscriptionPlan.Free, SubscriptionStatus.Cancelled, null, cancellationToken);
            return;
        }

        var plan = await PlanForPriceAsync(live.Items?.Data?.FirstOrDefault()?.Price?.Id, cancellationToken);
        if (plan == null)
        {
            // Erro e não aviso: o cliente está a pagar e não recebe o plano. Não se lança exceção porque
            // repetir a entrega não resolve um preço desconhecido.
            _logger.LogError("Stripe subscription {SubId} of household {HouseholdId} is live but has an unrecognised price: customer PAID without getting the plan", live.Id, householdId);
            return;
        }

        await _subscriptionService.SyncStripeSubscriptionAsync(
            householdId, plan.Value, SubscriptionStatus.Active, live.Id, cancellationToken);

        if (plan == SubscriptionPlan.Couple && (live.CancelAtPeriodEnd || live.CancelAt != null))
            await _subscriptionService.WarnCoupleEndingAsync(householdId, live.Id, live.CancelAt ?? live.CurrentPeriodEnd, cancellationToken);
    }

    /// <summary>
    /// Evento de um cliente sem agregado. É normal depois de cancelar (o agregado foi apagado ao entrar num
    /// casal); com uma subscrição ainda viva, alguém está a pagar sem ter plano → erro.
    /// </summary>
    private async Task ReportOrphanCustomerAsync(string eventId, string customerId, CancellationToken cancellationToken)
    {
        StripeSubscription? live = null;
        try
        {
            live = StripeSubscriptionRules.PickLive(await ListSubscriptionsAsync(customerId, cancellationToken));
        }
        catch (StripeException ex) when (ex.StripeError?.Code == "resource_missing")
        {
            // Cliente apagado no Stripe: já não paga nada.
        }

        if (live != null)
            _logger.LogError("Stripe event {EventId}: customer {CustomerId} has no household but subscription {SubId} is live: customer PAYS without a plan", eventId, customerId, live.Id);
        else
            _logger.LogInformation("Stripe event {EventId}: customer {CustomerId} has no household and no live subscription", eventId, customerId);
    }

    /// <summary>Todas as subscrições do cliente exceto as canceladas (o que o Stripe devolve sem filtro).</summary>
    private static async Task<List<StripeSubscription>> ListSubscriptionsAsync(string customerId, CancellationToken cancellationToken)
    {
        var subs = await new Stripe.SubscriptionService().ListAsync(new SubscriptionListOptions
        {
            Customer = customerId,
            Limit = 100,
            Expand = new List<string> { "data.items.data.price" }
        }, null, cancellationToken);
        return subs.Data;
    }

    private async Task CancelNowAsync(StripeSubscription sub, CancellationToken cancellationToken)
    {
        await new Stripe.SubscriptionService().CancelAsync(
            sub.Id, new SubscriptionCancelOptions { InvoiceNow = false, Prorate = false }, null, cancellationToken);
        _logger.LogInformation("Stripe subscription {SubId} cancelled", sub.Id);
    }

    private async Task<(StripeSubscription Subscription, WithdrawalOffer Offer)?> FindWithdrawableAsync(string customerId, CancellationToken cancellationToken)
    {
        var sub = StripeSubscriptionRules.PickLive(await ListSubscriptionsAsync(customerId, cancellationToken));
        if (sub == null || !StripeSubscriptionRules.CanWithdraw(sub.Created, DateTime.UtcNow)) return null;

        var price = sub.Items?.Data?.FirstOrDefault()?.Price;
        if (await PlanForPriceAsync(price?.Id, cancellationToken) is not { } plan) return null;

        var paid = (await PaidChargesAsync(sub, cancellationToken)).Sum(c => c.Amount - c.AmountRefunded);
        return (sub, new WithdrawalOffer(StripeSubscriptionRules.WithdrawalDeadline(sub.Created), paid, price?.Currency ?? _options.Currency, plan));
    }

    /// <summary>
    /// Parte paga e não usada, calculada pelo próprio Stripe (pré-visualização da fatura de um cancelamento
    /// imediato: já conta com descontos e mudanças de plano), mais crédito que o cliente ainda tivesse.
    /// </summary>
    private static async Task<long> UnusedAmountAsync(StripeSubscription sub, CancellationToken cancellationToken)
    {
        var preview = await new InvoiceService().CreatePreviewAsync(new InvoiceCreatePreviewOptions
        {
            Customer = sub.CustomerId,
            Subscription = sub.Id,
            SubscriptionDetails = new InvoiceSubscriptionDetailsOptions
            {
                CancelNow = true,
                ProrationBehavior = "always_invoice"
            }
        }, null, cancellationToken);

        var unused = -preview.Lines.Data.Where(l => l.Proration).Sum(l => l.Amount);
        return Math.Max(0, unused) + Math.Max(0, -await GetBalanceAsync(sub.CustomerId, cancellationToken));
    }

    /// <summary>Saldo do cliente no Stripe (negativo = crédito a favor dele).</summary>
    private static async Task<long> GetBalanceAsync(string customerId, CancellationToken cancellationToken) =>
        (await new CustomerService().GetAsync(customerId, null, null, cancellationToken)).Balance;

    /// <summary>
    /// Repõe o crédito do cliente como estava antes desta subscrição. Descer de plano dá crédito; devolver tudo
    /// o que foi pago e deixar o crédito seria devolver a dobrar.
    /// </summary>
    private async Task UndoCreditAsync(StripeSubscription sub, CancellationToken cancellationToken)
    {
        var invoices = await new InvoiceService().ListAsync(new InvoiceListOptions
        {
            Subscription = sub.Id,
            Status = "paid",
            Limit = 100
        }, null, cancellationToken);

        var cents = StripeSubscriptionRules.CreditToRemove(
            invoices.Data.Select(i => (i.StartingBalance, i.EndingBalance ?? i.StartingBalance)),
            await GetBalanceAsync(sub.CustomerId, cancellationToken));
        await AdjustCreditAsync(sub, cents, "withdrawal", cancellationToken);
    }

    /// <summary>
    /// Retira <paramref name="cents"/> ao crédito do cliente (negativo = devolve crédito). Tal como os reembolsos,
    /// leva o motivo na metadata para não repetir numa nova tentativa.
    /// </summary>
    private async Task AdjustCreditAsync(StripeSubscription sub, long cents, string reason, CancellationToken cancellationToken)
    {
        if (cents == 0) return;

        var service = new CustomerBalanceTransactionService();
        var done = await service.ListAsync(sub.CustomerId, new CustomerBalanceTransactionListOptions { Limit = 100 }, null, cancellationToken);
        if (done.Data.Any(t => t.Metadata != null
                && t.Metadata.GetValueOrDefault("finora_reason") == reason
                && t.Metadata.GetValueOrDefault("subscription") == sub.Id))
            return;

        await service.CreateAsync(sub.CustomerId, new CustomerBalanceTransactionCreateOptions
        {
            Amount = cents,
            Currency = sub.Currency,
            Metadata = new Dictionary<string, string> { ["finora_reason"] = reason, ["subscription"] = sub.Id }
        }, null, cancellationToken);
        _logger.LogInformation("Customer {CustomerId} credit reduced by {Amount} ({Reason})", sub.CustomerId, cents, reason);
    }

    /// <summary>Pagamentos feitos por esta subscrição, do mais recente para o mais antigo.</summary>
    private static async Task<List<Charge>> PaidChargesAsync(StripeSubscription sub, CancellationToken cancellationToken)
    {
        var invoices = await new InvoiceService().ListAsync(new InvoiceListOptions
        {
            Subscription = sub.Id,
            Status = "paid",
            Limit = 100,
            Expand = new List<string> { "data.charge" }
        }, null, cancellationToken);
        return invoices.Data.OrderByDescending(i => i.Created).Select(i => i.Charge).Where(c => c is { Paid: true }).ToList();
    }

    /// <summary>
    /// Devolve até <paramref name="cents"/> aos cartões usados, começando pelo pagamento mais recente. Cada
    /// reembolso leva o motivo na metadata: se já houver um igual (nova tentativa após uma falha), não repete.
    /// </summary>
    private async Task RefundAsync(StripeSubscription sub, long cents, string reason, CancellationToken cancellationToken)
    {
        var refunds = new RefundService();
        foreach (var charge in await PaidChargesAsync(sub, cancellationToken))
        {
            if (cents <= 0) return;
            var refundable = charge.Amount - charge.AmountRefunded;

            if (charge.AmountRefunded > 0)
            {
                var done = await refunds.ListAsync(new RefundListOptions { Charge = charge.Id, Limit = 100 }, null, cancellationToken);
                var same = done.Data.Where(x => x.Metadata != null && x.Metadata.GetValueOrDefault("finora_reason") == reason).Sum(x => x.Amount);
                // Parcial já feito: o valor "por usar" muda a cada segundo, por isso dá-se por concluído.
                if (same > 0 && refundable > 0 && cents != long.MaxValue) return;
                cents -= same;
            }

            var amount = Math.Min(refundable, cents);
            if (amount <= 0) continue;
            await refunds.CreateAsync(new RefundCreateOptions
            {
                Charge = charge.Id,
                Amount = amount,
                Reason = "requested_by_customer",
                Metadata = new Dictionary<string, string> { ["finora_reason"] = reason, ["subscription"] = sub.Id }
            }, null, cancellationToken);
            _logger.LogInformation("Refunded {Amount} on {ChargeId} ({Reason})", amount, charge.Id, reason);
            cents -= amount;
        }
    }

    private static async Task ExpireOpenCheckoutsAsync(string customerId, CancellationToken cancellationToken)
    {
        var service = new Stripe.Checkout.SessionService();
        var open = await service.ListAsync(new Stripe.Checkout.SessionListOptions
        {
            Customer = customerId,
            Status = "open",
            Limit = 100
        }, null, cancellationToken);

        foreach (var session in open.Data)
        {
            try
            {
                await service.ExpireAsync(session.Id, null, null, cancellationToken);
            }
            catch (StripeException ex) when (ex.StripeError?.Type == "invalid_request_error")
            {
                // Concluída ou expirada entretanto — quem chama relê as subscrições a seguir.
            }
        }
    }

    private Task<string?> GetCustomerIdAsync(Guid householdId, CancellationToken cancellationToken) =>
        _db.Households
            .AsNoTracking()
            .Where(h => h.Id == householdId && h.StripeCustomerId != null && h.StripeCustomerId != "")
            .Select(h => h.StripeCustomerId)
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>
    /// URL da página de confirmação do Stripe para trocar o plano/intervalo de uma subscrição existente.
    /// O Stripe mostra o resumo (plano novo + valor proporcional de hoje, <c>always_invoice</c>) e só aplica
    /// a mudança quando o utilizador confirma; depois volta a <c>/subscription?checkout=success</c>.
    /// </summary>
    private async Task<string> CreatePlanChangeConfirmUrlAsync(StripeSubscription sub, string customerId, string priceId, string appBase, CancellationToken cancellationToken)
    {
        var item = sub.Items?.Data?.FirstOrDefault()
            ?? throw new InvalidOperationException($"Subscrição {sub.Id} sem itens.");
        if (item.Price?.Id == priceId)
            return $"{appBase}/subscription"; // já está neste plano/intervalo

        var configurationId = await EnsurePlanChangePortalConfigurationAsync(cancellationToken);

        var session = await new Stripe.BillingPortal.SessionService().CreateAsync(
            new Stripe.BillingPortal.SessionCreateOptions
            {
                Customer = customerId,
                Configuration = configurationId,
                Locale = Texts.Current,
                ReturnUrl = $"{appBase}/subscription",
                FlowData = new Stripe.BillingPortal.SessionFlowDataOptions
                {
                    Type = "subscription_update_confirm",
                    SubscriptionUpdateConfirm = new Stripe.BillingPortal.SessionFlowDataSubscriptionUpdateConfirmOptions
                    {
                        Subscription = sub.Id,
                        Items = new List<Stripe.BillingPortal.SessionFlowDataSubscriptionUpdateConfirmItemOptions>
                        {
                            new() { Id = item.Id, Price = priceId, Quantity = 1 }
                        }
                    },
                    AfterCompletion = new Stripe.BillingPortal.SessionFlowDataAfterCompletionOptions
                    {
                        Type = "redirect",
                        Redirect = new Stripe.BillingPortal.SessionFlowDataAfterCompletionRedirectOptions
                        {
                            ReturnUrl = $"{appBase}/subscription?checkout=success"
                        }
                    }
                }
            }, null, cancellationToken);

        return session.Url;
    }

    // Configuração do Customer Portal usada só no fluxo de mudança de plano: tem de listar os produtos
    // e preços para onde se pode mudar. Os preços dependem dos montantes nas env vars, por isso a
    // configuração é identificada por uma assinatura dos 4 price ids (muda a env → configuração nova).
    private static string? _planChangeConfigId;
    private static string? _planChangeConfigSignature;
    private static readonly SemaphoreSlim PortalConfigLock = new(1, 1);

    private async Task<string> EnsurePlanChangePortalConfigurationAsync(CancellationToken cancellationToken)
    {
        var priceIds = new List<string>
        {
            await ResolvePriceIdAsync(SubscriptionPlan.Pro, BillingInterval.Monthly, cancellationToken),
            await ResolvePriceIdAsync(SubscriptionPlan.Pro, BillingInterval.Annual, cancellationToken),
            await ResolvePriceIdAsync(SubscriptionPlan.Couple, BillingInterval.Monthly, cancellationToken),
            await ResolvePriceIdAsync(SubscriptionPlan.Couple, BillingInterval.Annual, cancellationToken)
        };
        var signature = string.Join(",", priceIds);
        if (_planChangeConfigId != null && _planChangeConfigSignature == signature)
            return _planChangeConfigId;

        await PortalConfigLock.WaitAsync(cancellationToken);
        try
        {
            if (_planChangeConfigId != null && _planChangeConfigSignature == signature)
                return _planChangeConfigId;

            var configService = new Stripe.BillingPortal.ConfigurationService();
            // Metadata do Stripe: valores até 500 caracteres — guarda um hash curto da assinatura.
            var sigHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(signature)))[..32];

            var existing = await configService.ListAsync(new Stripe.BillingPortal.ConfigurationListOptions { Active = true, Limit = 100 }, null, cancellationToken);
            var match = existing.Data.FirstOrDefault(c =>
                c.Metadata != null && c.Metadata.TryGetValue("finora_plan_change", out var v) && v == sigHash);

            if (match == null)
            {
                // Produto de cada preço (lido do próprio preço, para não depender de caches).
                var products = new Dictionary<string, List<string>>();
                foreach (var id in priceIds)
                {
                    var price = await new PriceService().GetAsync(id, null, null, cancellationToken);
                    if (!products.TryGetValue(price.ProductId, out var list)) products[price.ProductId] = list = new List<string>();
                    list.Add(id);
                }

                match = await configService.CreateAsync(new Stripe.BillingPortal.ConfigurationCreateOptions
                {
                    Features = new Stripe.BillingPortal.ConfigurationFeaturesOptions
                    {
                        SubscriptionUpdate = new Stripe.BillingPortal.ConfigurationFeaturesSubscriptionUpdateOptions
                        {
                            Enabled = true,
                            DefaultAllowedUpdates = new List<string> { "price" },
                            ProrationBehavior = "always_invoice",
                            Products = products.Select(p => new Stripe.BillingPortal.ConfigurationFeaturesSubscriptionUpdateProductOptions
                            {
                                Product = p.Key,
                                Prices = p.Value
                            }).ToList()
                        },
                        SubscriptionCancel = new Stripe.BillingPortal.ConfigurationFeaturesSubscriptionCancelOptions { Enabled = true, Mode = "at_period_end" },
                        PaymentMethodUpdate = new Stripe.BillingPortal.ConfigurationFeaturesPaymentMethodUpdateOptions { Enabled = true },
                        InvoiceHistory = new Stripe.BillingPortal.ConfigurationFeaturesInvoiceHistoryOptions { Enabled = true }
                    },
                    Metadata = new Dictionary<string, string> { ["finora_plan_change"] = sigHash }
                }, null, cancellationToken);
                _logger.LogInformation("Stripe portal configuration {ConfigId} created for plan changes", match.Id);
            }

            _planChangeConfigId = match.Id;
            _planChangeConfigSignature = signature;
            return match.Id;
        }
        finally
        {
            PortalConfigLock.Release();
        }
    }

    private async Task<string> EnsureCustomerAsync(Guid householdId, CancellationToken cancellationToken)
    {
        var household = await _db.Households.FirstOrDefaultAsync(h => h.Id == householdId, cancellationToken)
            ?? throw new InvalidOperationException("Agregado não encontrado.");

        if (household.StripeCustomerId is { Length: > 0 } existing && await CustomerExistsAsync(existing, cancellationToken))
            return existing;

        var user = await _db.Users
            .AsNoTracking()
            .Where(u => u.HouseholdId == householdId)
            .OrderBy(u => u.IsCoupleGuest).ThenBy(u => u.CreatedAt) // quem paga é quem convidou
            .FirstOrDefaultAsync(cancellationToken);

        var customer = await new CustomerService().CreateAsync(new CustomerCreateOptions
        {
            Email = user?.Email,
            // O cliente vê este nome no portal e nas faturas: o da pessoa, não o do agregado.
            Name = $"{user?.FirstName} {user?.LastName}".Trim() is { Length: > 0 } fullName ? fullName : user?.Email,
            Metadata = new Dictionary<string, string> { ["householdId"] = householdId.ToString() }
        }, null, cancellationToken);

        household.StripeCustomerId = customer.Id;
        household.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);

        return customer.Id;
    }

    /// <summary>
    /// Falso se o cliente foi apagado ou é de outro modo do Stripe (ids de teste depois de passar a real) —
    /// sem isto esses agregados ficavam sem conseguir subscrever.
    /// </summary>
    private static async Task<bool> CustomerExistsAsync(string customerId, CancellationToken cancellationToken)
    {
        try
        {
            var customer = await new CustomerService().GetAsync(customerId, null, null, cancellationToken);
            return customer.Deleted != true;
        }
        catch (StripeException ex) when (ex.StripeError?.Code == "resource_missing")
        {
            return false;
        }
    }

    private async Task<string> ResolvePriceIdAsync(SubscriptionPlan plan, BillingInterval interval, CancellationToken cancellationToken)
    {
        var lookupKey = StripePriceCatalog.LookupKey(_options, plan, interval);
        if (PriceCache.TryGetValue(lookupKey, out var cached))
            return cached;

        var existing = await new PriceService().ListAsync(new PriceListOptions
        {
            LookupKeys = new List<string> { lookupKey },
            Active = true,
            Limit = 1
        }, null, cancellationToken);

        var price = existing.Data.FirstOrDefault();
        if (price == null)
        {
            var productId = await EnsureProductAsync(plan, cancellationToken);
            price = await new PriceService().CreateAsync(new PriceCreateOptions
            {
                Product = productId,
                Currency = _options.Currency,
                UnitAmount = StripePriceCatalog.AmountFor(_options, plan, interval),
                Recurring = new PriceRecurringOptions
                {
                    Interval = StripePriceCatalog.StripeRecurringInterval(interval)
                },
                LookupKey = lookupKey,
                TransferLookupKey = true,
                Metadata = new Dictionary<string, string>
                {
                    ["finora_plan"] = StripePriceCatalog.PlanKey(plan),
                    ["finora_interval"] = StripePriceCatalog.IntervalKey(interval)
                }
            }, null, cancellationToken);
        }

        PriceCache[lookupKey] = price.Id;
        return price.Id;
    }

    private async Task<string> EnsureProductAsync(SubscriptionPlan plan, CancellationToken cancellationToken)
    {
        var planKey = StripePriceCatalog.PlanKey(plan);
        if (ProductCache.TryGetValue(planKey, out var cached))
            return cached;

        var search = await new ProductService().SearchAsync(new ProductSearchOptions
        {
            Query = $"active:'true' AND metadata['finora_plan']:'{planKey}'",
            Limit = 1
        }, null, cancellationToken);

        var product = search.Data.FirstOrDefault();
        if (product == null)
        {
            product = await new ProductService().CreateAsync(new ProductCreateOptions
            {
                Name = StripePriceCatalog.ProductName(plan),
                Description = StripePriceCatalog.ProductDescription(plan),
                Images = new List<string> { StripePriceCatalog.ProductImageUrl },
                Metadata = new Dictionary<string, string> { ["finora_plan"] = planKey }
            }, null, cancellationToken);
        }

        ProductCache[planKey] = product.Id;
        return product.Id;
    }

    private async Task<SubscriptionPlan?> PlanForPriceAsync(string? priceId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(priceId)) return null;

        var price = await new PriceService().GetAsync(priceId, null, null, cancellationToken);

        if (StripePriceCatalog.TryParse(price.LookupKey, out var plan, out _))
            return plan;

        if (price.Metadata != null && price.Metadata.TryGetValue("finora_plan", out var fromMeta))
        {
            if (fromMeta == "pro") return SubscriptionPlan.Pro;
            if (fromMeta == "couple") return SubscriptionPlan.Couple;
        }

        return null;
    }

    private void EnsureConfigured()
    {
        if (string.IsNullOrWhiteSpace(_options.SecretKey))
            throw new InvalidOperationException("Stripe não está configurado (Stripe:SecretKey em falta).");
    }
}
