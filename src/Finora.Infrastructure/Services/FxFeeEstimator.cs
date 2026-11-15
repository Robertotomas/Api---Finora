using Finora.Domain.Enums;

namespace Finora.Infrastructure.Services;

/// <summary>
/// Estimativa da taxa de conversão de moeda da corretora a partir do extrato importado (lógica pura,
/// testável). Mesmas regras do frontend (<c>src/utils/brokerImport/fxFee.ts</c> — manter em sincronia):
/// descarta outliers (|taxa| &gt; 3%), exige ≥ 3 operações, mediana, arredonda a 0,05 e limita a 0–5.
/// </summary>
public static class FxFeeEstimator
{
    public const int MinSamples = 3;
    public const decimal MaxAbsPercent = 3m;
    public const decimal Step = 0.05m;
    public const decimal MaxPercent = 5m;

    /// <summary>
    /// Taxa implícita (%) de uma operação: compara o montante em € efetivamente pago/recebido com o valor
    /// ao câmbio de referência (BCE) da data. Compra: €/(qtd×preço×ref) − 1; venda: 1 − €/(qtd×preço×ref).
    /// Null se os dados não permitirem calcular.
    /// </summary>
    public static decimal? ImpliedFeePercent(InvestmentOperation operation, decimal quantity, decimal unitPrice, decimal amountEur, decimal referenceRateToEur)
    {
        var market = quantity * unitPrice * referenceRateToEur;
        if (market <= 0m || amountEur <= 0m) return null;
        var ratio = amountEur / market;
        return (operation == InvestmentOperation.Buy ? ratio - 1m : 1m - ratio) * 100m;
    }

    /// <summary>Agrega as taxas por operação. Null com menos de <see cref="MinSamples"/> válidas.</summary>
    public static (decimal Percent, int SampleSize)? Aggregate(IEnumerable<decimal> percents)
    {
        var valid = percents.Where(p => Math.Abs(p) <= MaxAbsPercent).OrderBy(p => p).ToList();
        if (valid.Count < MinSamples) return null;
        var mid = valid.Count / 2;
        var median = valid.Count % 2 == 1 ? valid[mid] : (valid[mid - 1] + valid[mid]) / 2m;
        var rounded = Math.Round(median / Step, MidpointRounding.AwayFromZero) * Step;
        return (Math.Clamp(rounded, 0m, MaxPercent), valid.Count);
    }
}
