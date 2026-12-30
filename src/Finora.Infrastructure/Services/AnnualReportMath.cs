namespace Finora.Infrastructure.Services;

public sealed record AnnualMonth(int Month, decimal Income, decimal Expenses)
{
    public decimal Savings => Income - Expenses;
}

/// <summary>Números do relatório anual que não saem diretamente do dashboard. Lógica pura, testável.</summary>
/// <param name="Months">Do 1.º mês com dados até dezembro (janeiro, se já havia dados de anos anteriores).</param>
/// <param name="Previous">Totais do ano anterior; null se esse ano não estiver completo (comparar meio ano com um inteiro engana).</param>
public sealed record AnnualSummary(IReadOnlyList<AnnualMonth> Months, (decimal Income, decimal Expenses)? Previous)
{
    public decimal AverageExpenses => Months.Count == 0 ? 0m : Months.Sum(m => m.Expenses) / Months.Count;
    public AnnualMonth? Best => Months.MaxBy(m => m.Savings);
    public AnnualMonth? Worst => Months.MinBy(m => m.Savings);
    public int PositiveMonths => Months.Count(m => m.Savings > 0m);

    /// <param name="data">Meses com movimentos (os que não têm podem faltar), de qualquer ano.</param>
    public static AnnualSummary Build(IEnumerable<(int Year, int Month, decimal Income, decimal Expenses)> data, int year)
    {
        var all = data.Where(d => d.Year <= year).ToList();
        var inYear = all.Where(d => d.Year == year).ToDictionary(d => d.Month);
        var first = all.Any(d => d.Year < year) ? 1 : inYear.Count == 0 ? 13 : inYear.Keys.Min();
        var months = Enumerable.Range(first, 13 - first)
            .Select(m => inYear.TryGetValue(m, out var d) ? new AnnualMonth(m, d.Income, d.Expenses) : new AnnualMonth(m, 0m, 0m))
            .ToList();

        var previous = all.Where(d => d.Year == year - 1).ToList();
        var complete = previous.Count > 0 && all.Any(d => d.Year < year - 1 || (d.Year == year - 1 && d.Month == 1));
        return new AnnualSummary(months, complete ? (previous.Sum(d => d.Income), previous.Sum(d => d.Expenses)) : null);
    }
}
