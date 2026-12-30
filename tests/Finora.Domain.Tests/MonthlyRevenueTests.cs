using Finora.Infrastructure.Services;

namespace Finora.Domain.Tests;

public class MonthlyRevenueTests
{
    [Theory]
    [InlineData(799, 1, "month", 1, 799)]
    [InlineData(7990, 1, "year", 1, 666)]  // 665,83 → 666
    [InlineData(1200, 2, "month", 3, 800)]
    public void MonthlyCents(long amount, long quantity, string interval, long count, long expected) =>
        Assert.Equal(expected, StripeSubscriptionRules.MonthlyCents(amount, quantity, interval, count));
}
