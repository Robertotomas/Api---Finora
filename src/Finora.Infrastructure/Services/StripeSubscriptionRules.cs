using StripeSubscription = Stripe.Subscription;

namespace Finora.Infrastructure.Services;

/// <summary>Regras puras sobre o estado das subscrições do Stripe (testáveis, sem chamadas externas).</summary>
public static class StripeSubscriptionRules
{
    /// <summary>
    /// Dá acesso ao plano pago? <c>past_due</c> conta: o Stripe ainda está a tentar cobrar. Quando desiste
    /// passa a <c>canceled</c>/<c>unpaid</c> e o acesso termina.
    /// </summary>
    public static bool IsLive(string? status) => status is "active" or "trialing" or "past_due";

    /// <summary>Valor por mês de um item de subscrição (anual = 1/12).</summary>
    public static long MonthlyCents(long unitAmount, long quantity, string? interval, long intervalCount)
    {
        var months = (interval == "year" ? 12 : 1) * Math.Max(1, intervalCount);
        return (long)Math.Round((decimal)unitAmount * quantity / months, MidpointRounding.AwayFromZero);
    }

    /// <summary>A subscrição que manda no plano: a mais recente das que dão acesso; null = Free.</summary>
    public static StripeSubscription? PickLive(IEnumerable<StripeSubscription> subscriptions) =>
        subscriptions.Where(s => IsLive(s.Status)).OrderByDescending(s => s.Created).FirstOrDefault();

    /// <summary>
    /// Último dia (hora de Lisboa) para desistir de uma subscrição nova com reembolso total: 14 dias sem contar
    /// o da subscrição (DL 24/2014); se calhar num fim de semana, passa para segunda-feira. Mudar de plano ou
    /// renovar não abre um prazo novo — conta a criação da subscrição.
    /// </summary>
    public static DateOnly WithdrawalDeadline(DateTime createdUtc)
    {
        var day = LisbonDate(createdUtc).AddDays(14);
        return day.DayOfWeek switch
        {
            DayOfWeek.Saturday => day.AddDays(2),
            DayOfWeek.Sunday => day.AddDays(1),
            _ => day
        };
    }

    public static bool CanWithdraw(DateTime createdUtc, DateTime nowUtc) =>
        LisbonDate(nowUtc) <= WithdrawalDeadline(createdUtc);

    /// <summary>
    /// Cêntimos a retirar ao crédito do cliente para anular o efeito das faturas de uma subscrição (saldos do
    /// Stripe: negativo = crédito). Nunca retira mais do que o crédito que existe; negativo = crédito gasto
    /// nesta subscrição, a devolver.
    /// </summary>
    public static long CreditToRemove(IEnumerable<(long Starting, long Ending)> invoices, long balance) =>
        Math.Min(invoices.Sum(i => i.Starting - i.Ending), Math.Max(0, -balance));

    private static DateOnly LisbonDate(DateTime utc) => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon")));
}
