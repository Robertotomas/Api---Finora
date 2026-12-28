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

    private static DateOnly LisbonDate(DateTime utc) => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon")));
}
