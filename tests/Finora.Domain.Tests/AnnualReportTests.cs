using Finora.Infrastructure.Services;

namespace Finora.Domain.Tests;

public class AnnualReportTests
{
    private static (int, int, decimal, decimal) M(int year, int month, decimal income, decimal expenses) => (year, month, income, expenses);

    [Fact]
    public void First_year_starts_in_the_first_month_with_data()
    {
        var s = AnnualSummary.Build([M(2026, 10, 1000, 400), M(2026, 12, 1000, 1200)], 2026);

        Assert.Equal([10, 11, 12], s.Months.Select(m => m.Month)); // novembro conta, a zeros
        Assert.Equal(1600m / 3, s.AverageExpenses);
        Assert.Equal(10, s.Best!.Month);
        Assert.Equal(12, s.Worst!.Month);
        Assert.Equal(1, s.PositiveMonths);
        Assert.Null(s.Previous);
    }

    [Fact]
    public void Compares_only_with_a_complete_previous_year()
    {
        Assert.Null(AnnualSummary.Build([M(2025, 6, 100, 50), M(2026, 1, 1, 1)], 2026).Previous);
        Assert.Equal((300m, 70m), AnnualSummary.Build([M(2025, 1, 100, 50), M(2025, 6, 200, 20), M(2026, 1, 1, 1)], 2026).Previous);
        // Janeiro sem movimentos, mas já usava a app antes: o ano está completo.
        Assert.Equal((200m, 20m), AnnualSummary.Build([M(2024, 12, 9, 9), M(2025, 6, 200, 20), M(2026, 1, 1, 1)], 2026).Previous);
    }

    [Fact]
    public void Ignores_later_years_and_survives_an_empty_one()
    {
        var s = AnnualSummary.Build([M(2027, 1, 500, 100)], 2026);
        Assert.Empty(s.Months);
        Assert.Equal(0m, s.AverageExpenses);
        Assert.Null(s.Best);
        Assert.Equal(12, AnnualSummary.Build([M(2025, 3, 1, 1), M(2026, 5, 1, 1)], 2026).Months.Count);
    }

    [Fact]
    public void Due_years_go_from_the_first_plan_to_the_last_closed_year()
    {
        Assert.Empty(ReportSchedule.DueYears(new DateTime(2026, 10, 4), false, new DateTime(2026, 12, 31)));
        Assert.Equal([2026], ReportSchedule.DueYears(new DateTime(2026, 10, 4), false, new DateTime(2027, 1, 1)));
        Assert.Equal([2026, 2027], ReportSchedule.DueYears(new DateTime(2026, 10, 4), false, new DateTime(2028, 5, 1)));
        Assert.Empty(ReportSchedule.DueYears(new DateTime(2027, 1, 2), false, new DateTime(2026, 12, 31)));
    }

    [Fact]
    public void Paying_from_january_still_gets_the_free_year_that_just_ended()
    {
        Assert.Equal([2026], ReportSchedule.DueYears(new DateTime(2027, 1, 5), true, new DateTime(2027, 1, 6)));
        Assert.Empty(ReportSchedule.DueYears(new DateTime(2027, 1, 5), false, new DateTime(2027, 1, 6))); // sem dados, nada
    }

    [Fact]
    public void Selling_with_profit_is_a_gain_not_a_loss()
    {
        // Valia 1500 (custo 1000) no início; vendeu tudo por 1600 e recebeu 20 de dividendos.
        var (abs, pct) = PortfolioPeriodMath.TotalReturn(1500, 1000, 0, 0, realized: 600, realizedCost: 1000, dividends: 20);
        Assert.Equal(120m, abs);
        Assert.Equal(8m, pct); // 120 / 1500
    }

    [Fact]
    public void Total_return_without_sales_matches_the_period_change()
    {
        Assert.Equal(PortfolioPeriodMath.PeriodChange(1000, 900, 2300, 2000), PortfolioPeriodMath.TotalReturn(1000, 900, 2300, 2000, 0, 0, 0));
    }
}
