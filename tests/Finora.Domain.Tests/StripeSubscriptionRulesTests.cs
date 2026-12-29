using Finora.Infrastructure.Services;
using Xunit;
using StripeSubscription = Stripe.Subscription;

namespace Finora.Domain.Tests;

public class StripeSubscriptionRulesTests
{
    private static StripeSubscription Sub(string id, string status, int day) =>
        new() { Id = id, Status = status, Created = new DateTime(2026, 12, day, 0, 0, 0, DateTimeKind.Utc) };

    [Theory]
    [InlineData("active", true)]
    [InlineData("trialing", true)]
    [InlineData("past_due", true)]
    [InlineData("incomplete", false)]
    [InlineData("incomplete_expired", false)]
    [InlineData("unpaid", false)]
    [InlineData("paused", false)]
    [InlineData("canceled", false)]
    [InlineData(null, false)]
    public void IsLive_only_for_states_that_grant_access(string? status, bool expected) =>
        Assert.Equal(expected, StripeSubscriptionRules.IsLive(status));

    [Theory]
    [InlineData("2026-12-01T10:00:00Z", "2026-12-15")] // 14 dias sem contar o da subscrição
    [InlineData("2026-12-05T10:00:00Z", "2026-12-21")] // acabava num sábado → segunda
    [InlineData("2026-12-06T10:00:00Z", "2026-12-21")] // acabava num domingo → segunda
    [InlineData("2026-07-06T23:30:00Z", "2026-07-21")] // em Lisboa já era dia 7
    public void WithdrawalDeadline_is_14_days_in_Lisbon(string created, string deadline)
    {
        var utc = DateTime.Parse(created).ToUniversalTime();
        var last = DateOnly.Parse(deadline);
        Assert.Equal(last, StripeSubscriptionRules.WithdrawalDeadline(utc));
        Assert.True(StripeSubscriptionRules.CanWithdraw(utc, last.ToDateTime(new TimeOnly(20, 0), DateTimeKind.Utc)));
        Assert.False(StripeSubscriptionRules.CanWithdraw(utc, last.AddDays(1).ToDateTime(new TimeOnly(1, 0), DateTimeKind.Utc)));
    }

    [Fact]
    public void PickLive_ignores_a_newer_dead_subscription()
    {
        // O evento "deleted" de uma subscrição antiga não pode deitar abaixo a que está a ser paga.
        var picked = StripeSubscriptionRules.PickLive([Sub("dead", "canceled", 20), Sub("paid", "active", 10)]);
        Assert.Equal("paid", picked?.Id);
    }

    [Fact]
    public void PickLive_prefers_the_most_recent_and_returns_null_without_live()
    {
        Assert.Equal("new", StripeSubscriptionRules.PickLive([Sub("old", "active", 1), Sub("new", "past_due", 2)])?.Id);
        Assert.Null(StripeSubscriptionRules.PickLive([Sub("x", "unpaid", 1)]));
    }

    [Fact]
    public void CreditToRemove_undoes_only_what_the_subscription_changed()
    {
        // Couple anual → Pro mensal deu 122 € de crédito: sai todo.
        Assert.Equal(12200, StripeSubscriptionRules.CreditToRemove([(0, 0), (0, -12200)], -12200));
        // Já havia 5 € antes desta subscrição: ficam.
        Assert.Equal(300, StripeSubscriptionRules.CreditToRemove([(-500, -500), (-500, -800)], -800));
        // Parte do crédito já foi gasta fora destas faturas: nunca deixa o cliente a dever.
        Assert.Equal(100, StripeSubscriptionRules.CreditToRemove([(0, -400)], -100));
        // A subscrição foi paga com crédito anterior: devolve-se.
        Assert.Equal(-500, StripeSubscriptionRules.CreditToRemove([(-500, 0)], 0));
        Assert.Equal(0, StripeSubscriptionRules.CreditToRemove([(0, 0)], 0));
    }
}
