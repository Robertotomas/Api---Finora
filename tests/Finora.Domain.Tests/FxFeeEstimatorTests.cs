using Finora.Domain.Enums;
using Finora.Infrastructure.Services;
using Xunit;

namespace Finora.Domain.Tests;

public class FxFeeEstimatorTests
{
    [Fact]
    public void ImpliedFee_Buy_PaidMoreThanReference()
    {
        // 2 × 100 USD × 0,9 = 180 € de referência; pagou 180,90 € → 0,5%
        var pct = FxFeeEstimator.ImpliedFeePercent(InvestmentOperation.Buy, 2m, 100m, 180.90m, 0.9m);
        Assert.Equal(0.5m, pct);
    }

    [Fact]
    public void ImpliedFee_Sell_ReceivedLessThanReference()
    {
        // 1 × 100 USD × 0,9 = 90 €; recebeu 89,55 € → 0,5%
        var pct = FxFeeEstimator.ImpliedFeePercent(InvestmentOperation.Sell, 1m, 100m, 89.55m, 0.9m);
        Assert.Equal(0.5m, pct);
    }

    [Fact]
    public void ImpliedFee_InvalidInputs_ReturnNull()
    {
        Assert.Null(FxFeeEstimator.ImpliedFeePercent(InvestmentOperation.Buy, 0m, 100m, 10m, 0.9m));
        Assert.Null(FxFeeEstimator.ImpliedFeePercent(InvestmentOperation.Buy, 1m, 100m, 0m, 0.9m));
        Assert.Null(FxFeeEstimator.ImpliedFeePercent(InvestmentOperation.Buy, 1m, 100m, 10m, 0m));
    }

    [Fact]
    public void Aggregate_MedianRoundedToNearest005()
    {
        var r = FxFeeEstimator.Aggregate(new[] { 0.48m, 0.52m, 0.51m, 0.43m });
        Assert.NotNull(r);
        Assert.Equal(0.5m, r!.Value.Percent); // mediana 0,495 → 0,50
        Assert.Equal(4, r.Value.SampleSize);
    }

    [Fact]
    public void Aggregate_DiscardsOutliers_AndRequiresThreeSamples()
    {
        Assert.Null(FxFeeEstimator.Aggregate(new[] { 0.5m, 0.5m }));
        Assert.Null(FxFeeEstimator.Aggregate(new[] { 0.5m, 0.5m, 3.5m }));
        var r = FxFeeEstimator.Aggregate(new[] { 0.5m, 0.5m, 0.5m, 4m, -6m });
        Assert.Equal(0.5m, r!.Value.Percent);
        Assert.Equal(3, r.Value.SampleSize);
    }

    [Fact]
    public void Aggregate_ClampsNegativeToZero()
    {
        var r = FxFeeEstimator.Aggregate(new[] { -0.2m, -0.3m, -0.1m });
        Assert.Equal(0m, r!.Value.Percent);
    }
}
