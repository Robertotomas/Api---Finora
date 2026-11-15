using Finora.Infrastructure.Services;

namespace Finora.Domain.Tests;

// Resultado do período dos investimentos (relatório mensal) — espelho de periodChange (frontend, heroSeries.ts).
public class PortfolioPeriodMathTests
{
    [Fact]
    public void PeriodChange_WithoutNewMoney_IsSimpleReturn()
    {
        var (abs, pct) = PortfolioPeriodMath.PeriodChange(1000m, 800m, 1100m, 800m);
        Assert.Equal(100m, abs);
        Assert.Equal(10m, pct);
    }

    [Fact]
    public void PeriodChange_NewMoneyIsNotProfit()
    {
        // Investiu mais 500 € e o valor subiu 520 € → ganho de 20 €, % sobre 1000 + 500.
        var (abs, pct) = PortfolioPeriodMath.PeriodChange(1000m, 800m, 1520m, 1300m);
        Assert.Equal(20m, abs);
        Assert.Equal(20m / 1500m * 100m, pct);
    }

    [Fact]
    public void PeriodChange_FromZero_IsTotalReturnOnNewMoney()
    {
        var (abs, pct) = PortfolioPeriodMath.PeriodChange(0m, 0m, 1050m, 1000m);
        Assert.Equal(50m, abs);
        Assert.Equal(5m, pct);
    }

    [Fact]
    public void PeriodChange_NoBase_PctIsNull()
    {
        var (abs, pct) = PortfolioPeriodMath.PeriodChange(0m, 0m, 0m, 0m);
        Assert.Equal(0m, abs);
        Assert.Null(pct);
    }

    [Fact]
    public void PeriodChange_FullySoldInPeriod_LosesStartGainOnly()
    {
        // Vendida: fim a 0/0 → a variação é o ganho que existia no início (realizado sai do valor−custo).
        var (abs, _) = PortfolioPeriodMath.PeriodChange(1200m, 1000m, 0m, 0m);
        Assert.Equal(-200m, abs);
    }

    [Fact]
    public void TopMovers_SplitsAndOrdersAndCaps()
    {
        var items = new[] { ("A", 50m), ("B", -10m), ("C", 0m), ("D", 120m), ("E", -80m), ("F", 5m), ("G", 30m), ("H", -1m), ("I", -40m) };
        var (gainers, losers) = PortfolioPeriodMath.TopMovers(items, i => i.Item2, 3);
        Assert.Equal(new[] { "D", "A", "G" }, gainers.Select(g => g.Item1));
        Assert.Equal(new[] { "E", "I", "B" }, losers.Select(l => l.Item1));
    }

    [Fact]
    public void TopMovers_ExcludesZeroChanges()
    {
        var (gainers, losers) = PortfolioPeriodMath.TopMovers(new[] { 0m, 0m }, x => x);
        Assert.Empty(gainers);
        Assert.Empty(losers);
    }
}
