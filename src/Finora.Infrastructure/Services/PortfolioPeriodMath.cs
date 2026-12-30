namespace Finora.Infrastructure.Services;

/// <summary>
/// Variação de uma carteira/posição num período — espelho de <c>periodChange</c> (frontend, charts/heroSeries.ts).
/// Lógica pura, testável.
/// </summary>
public static class PortfolioPeriodMath
{
    /// <summary>
    /// Resultado do período = variação do ganho (valor − custo) entre o início e o fim — dinheiro novo não conta
    /// como lucro. A % é relativa ao valor inicial + dinheiro novo (aumento do custo); null se essa base ≤ 0.
    /// </summary>
    public static (decimal Abs, decimal? Pct) PeriodChange(decimal startValue, decimal startCost, decimal endValue, decimal endCost)
    {
        var abs = (endValue - endCost) - (startValue - startCost);
        var basis = startValue + (endCost - startCost);
        return (abs, basis > 0m ? abs / basis * 100m : null);
    }

    /// <summary>
    /// Resultado total do período: variação do ganho em carteira + ganhos realizados em vendas + dividendos. Sem os
    /// realizados, vender uma posição com lucro parecia uma perda. A % é sobre o valor inicial + compras do período
    /// (aumento do custo + custo do que se vendeu).
    /// </summary>
    public static (decimal Abs, decimal? Pct) TotalReturn(decimal startValue, decimal startCost, decimal endValue, decimal endCost,
        decimal realized, decimal realizedCost, decimal dividends)
    {
        var abs = PeriodChange(startValue, startCost, endValue, endCost).Abs + realized + dividends;
        var basis = startValue + (endCost - startCost) + realizedCost;
        return (abs, basis > 0m ? abs / basis * 100m : null);
    }

    /// <summary>
    /// Maiores subidas (variação &gt; 0, por ordem decrescente) e maiores descidas (variação &lt; 0, da pior para a menos má),
    /// no máximo <paramref name="count"/> de cada. Variações nulas ficam de fora.
    /// </summary>
    public static (IReadOnlyList<T> Gainers, IReadOnlyList<T> Losers) TopMovers<T>(IEnumerable<T> items, Func<T, decimal> change, int count = 3)
    {
        var list = items.ToList();
        var gainers = list.Where(i => change(i) > 0m).OrderByDescending(change).Take(count).ToList();
        var losers = list.Where(i => change(i) < 0m).OrderBy(change).Take(count).ToList();
        return (gainers, losers);
    }
}
