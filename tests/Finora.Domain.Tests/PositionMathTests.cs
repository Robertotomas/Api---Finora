using Finora.Application.Interfaces;
using Finora.Domain.Entities;
using Finora.Domain.Enums;
using Finora.Infrastructure.Services;

namespace Finora.Domain.Tests;

// Ganhos realizados pelo custo médio ponderado (à data de cada venda) + variação do dia.
public class PositionMathTests
{
    private static InvestmentTransaction Tx(InvestmentOperation op, string date, decimal qty, decimal price,
        decimal commission = 0m, decimal fx = 1m, decimal fxFee = 0m) => new()
    {
        Operation = op, Quantity = qty, UnitPrice = price, Commission = commission,
        FxRateToEur = fx, FxFeePercent = fxFee,
        Date = DateTime.SpecifyKind(DateTime.Parse(date), DateTimeKind.Utc),
    };

    private const InvestmentOperation Buy = InvestmentOperation.Buy;
    private const InvestmentOperation Sell = InvestmentOperation.Sell;

    [Fact]
    public void OnlyBuys_NoRealizedGain_InvestedIsTotalCost()
    {
        var l = PositionMath.Compute(new[] { Tx(Buy, "2024-01-10", 2, 100), Tx(Buy, "2024-02-10", 2, 200) });
        Assert.Equal(4m, l.NetQuantity);
        Assert.Equal(150m, l.AverageCostEur);
        Assert.Equal(600m, l.InvestedEur);
        Assert.Equal(0m, l.RealizedGainEur);
        Assert.Equal(600m, l.TotalBuyCostEur);
        Assert.False(l.HasSales);
    }

    [Fact]
    public void Sale_RealizesAgainstAverageCost_AndKeepsAverage()
    {
        // Custo médio 150; vende 1 a 300 → realiza 150. Restam 3 a 150 = 450.
        var l = PositionMath.Compute(new[]
        {
            Tx(Buy, "2024-01-10", 2, 100), Tx(Buy, "2024-02-10", 2, 200), Tx(Sell, "2024-03-10", 1, 300),
        });
        Assert.Equal(150m, l.RealizedGainEur);
        Assert.Equal(150m, l.RealizedCostEur);
        Assert.Equal(450m, l.InvestedEur);
        Assert.Equal(150m, l.AverageCostEur);
        Assert.True(l.HasSales);
    }

    [Fact]
    public void AverageAtTimeOfSale_IgnoresLaterBuys()
    {
        // Compra 1 a 100, vende-a a 120 (+20); depois compra 1 a 500. O ganho realizado não muda com a compra posterior.
        var l = PositionMath.Compute(new[]
        {
            Tx(Buy, "2024-01-10", 1, 100), Tx(Sell, "2024-02-10", 1, 120), Tx(Buy, "2024-03-10", 1, 500),
        });
        Assert.Equal(20m, l.RealizedGainEur);
        Assert.Equal(500m, l.AverageCostEur); // posição recomeça após fechar
        Assert.Equal(500m, l.InvestedEur);
    }

    [Fact]
    public void ClosedPosition_RealizedEqualsProceedsMinusCost_AndInvestedZero()
    {
        var l = PositionMath.Compute(new[]
        {
            Tx(Buy, "2024-01-10", 10, 10, commission: 2), // custo 102
            Tx(Sell, "2024-05-10", 10, 8, commission: 1), // receita 79
        });
        Assert.Equal(0m, l.NetQuantity);
        Assert.Equal(0m, l.InvestedEur);
        Assert.Equal(-23m, l.RealizedGainEur);
        Assert.Equal(102m, l.RealizedCostEur);
    }

    [Fact]
    public void ForeignCurrency_UsesFxOfEachTransaction_AndFxFee()
    {
        // Compra 10 × 10 USD a 0,9 (+1% fee) = 90,9 €; vende 10 × 12 USD a 0,8 (−1% fee) = 95,04 €.
        var l = PositionMath.Compute(new[]
        {
            Tx(Buy, "2024-01-10", 10, 10, fx: 0.9m, fxFee: 1m),
            Tx(Sell, "2024-06-10", 10, 12, fx: 0.8m, fxFee: 1m),
        });
        Assert.Equal(95.04m - 90.9m, l.RealizedGainEur);
    }

    [Fact]
    public void Splits_AdjustQuantity_SoSaleAfterSplitIsMatched()
    {
        // Compra 1 a 400 antes de um split 4:1; vende as 4 ações a 120 → receita 480, ganho 80.
        var splits = new[] { new StockSplit(new DateOnly(2024, 3, 1), 4m) };
        var l = PositionMath.Compute(new[]
        {
            Tx(Buy, "2024-01-10", 1, 400), Tx(Sell, "2024-04-10", 4, 120),
        }, splits);
        Assert.Equal(0m, l.NetQuantity);
        Assert.Equal(80m, l.RealizedGainEur);
        Assert.Equal(400m, l.RealizedCostEur);
    }

    [Fact]
    public void OverSelling_DoesNotInventGain()
    {
        // Ledger incompleto: comprou 1 a 100, vendeu 2 a 150. Só 1 existia → receita proporcional (150), ganho 50.
        var l = PositionMath.Compute(new[] { Tx(Buy, "2024-01-10", 1, 100), Tx(Sell, "2024-02-10", 2, 150) });
        Assert.Equal(50m, l.RealizedGainEur);
        Assert.Equal(-1m, l.NetQuantity);
        Assert.Equal(0m, l.InvestedEur);
    }

    [Fact]
    public void Order_IsChronological_NotInsertion()
    {
        var l = PositionMath.Compute(new[] { Tx(Sell, "2024-02-10", 1, 150), Tx(Buy, "2024-01-10", 1, 100) });
        Assert.Equal(50m, l.RealizedGainEur);
    }

    [Fact]
    public void DayChange_UsesPreviousCloseAndFx()
    {
        var d = PositionMath.DayChange(10m, 110m, 100m, 0.5m);
        Assert.NotNull(d);
        Assert.Equal(50m, d!.Value.Eur);
        Assert.Equal(10m, d.Value.Pct);
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(10, 0)]
    public void DayChange_UnknownWithoutQuantityOrPreviousClose(int qty, int prev)
    {
        Assert.Null(PositionMath.DayChange(qty, 110m, prev == 0 ? null : prev, 1m));
    }

    // ── Taxa de conversão da corretora sobre o valor (SellFxFeeFactor) ──

    [Fact]
    public void SellFxFeeFactor_Eur_IsOne_EvenWithFees()
    {
        var txs = new[] { Tx(Buy, "2024-01-10", 1, 100, fxFee: 0.5m) };
        Assert.Equal(1m, PositionMath.SellFxFeeFactor(txs, "EUR", 0.5m));
        Assert.Equal(1m, PositionMath.SellFxFeeFactor(txs, "eur", 0.5m));
    }

    [Fact]
    public void SellFxFeeFactor_ExplicitTxFee_WinsOverHouseholdDefault()
    {
        // A transação mais recente com taxa > 0 define a taxa (lançamentos manuais).
        var txs = new[]
        {
            Tx(Buy, "2024-01-10", 1, 100, fxFee: 0.25m),
            Tx(Buy, "2024-03-10", 1, 100, fxFee: 1m),
            Tx(Buy, "2024-04-10", 1, 100), // sem taxa → ignorada
        };
        Assert.Equal(0.99m, PositionMath.SellFxFeeFactor(txs, "USD", 0.5m));
    }

    [Fact]
    public void SellFxFeeFactor_NoTxFee_FallsBackToHouseholdDefault()
    {
        // Importações XTB: FxFeePercent = 0 → usa a taxa do agregado (0,5%).
        var txs = new[] { Tx(Buy, "2024-01-10", 8, 100, fx: 0.9m) };
        Assert.Equal(0.995m, PositionMath.SellFxFeeFactor(txs, "USD", 0.5m));
    }

    [Fact]
    public void SellFxFeeFactor_ZeroDefault_NoTxFee_IsOne()
    {
        var txs = new[] { Tx(Buy, "2024-01-10", 1, 100) };
        Assert.Equal(1m, PositionMath.SellFxFeeFactor(txs, "USD", 0m));
        Assert.Equal(1m, PositionMath.SellFxFeeFactor(Array.Empty<InvestmentTransaction>(), "USD", 0m));
    }

    [Fact]
    public void SellFxFeeFactor_ClampsTo0And100()
    {
        var txs = new[] { Tx(Buy, "2024-01-10", 1, 100) };
        Assert.Equal(0m, PositionMath.SellFxFeeFactor(txs, "USD", 150m));
        Assert.Equal(1m, PositionMath.SellFxFeeFactor(txs, "USD", -3m));
        Assert.Equal(0m, PositionMath.SellFxFeeFactor(new[] { Tx(Buy, "2024-01-10", 1, 100, fxFee: 250m) }, "USD", 0m));
    }
}
