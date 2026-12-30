namespace Finora.Infrastructure.Services;

/// <summary>Quais meses devem ter relatório mensal. Lógica pura, testável.</summary>
public static class ReportSchedule
{
    /// <summary>
    /// Meses fechados desde o início do plano pago: do mês de <paramref name="planStart"/> (<b>inclusive</b>)
    /// até ao mês anterior a <paramref name="localNow"/>. O mês em que se subscreve (ou muda de plano, que cria
    /// uma subscrição nova) também tem relatório — cobre o mês inteiro, não só desde o dia da subscrição.
    /// O mês corrente nunca entra (ainda não fechou).
    /// </summary>
    public static IEnumerable<(int Year, int Month)> DueMonths(DateTime planStart, DateTime localNow)
    {
        var y = planStart.Year;
        var m = planStart.Month;
        while (y < localNow.Year || (y == localNow.Year && m < localNow.Month))
        {
            yield return (y, m);
            if (++m > 12) { m = 1; y++; }
        }
    }

    /// <summary>
    /// Anos já terminados desde o do primeiro plano pago (<b>inclusive</b>, com o ano inteiro). Se já havia dados no ano
    /// antes desse (ex.: um ano no Free e subscreve em janeiro), esse também conta.
    /// </summary>
    public static IEnumerable<int> DueYears(DateTime firstPlanStart, bool hasDataYearBefore, DateTime localNow)
    {
        var first = hasDataYearBefore ? firstPlanStart.Year - 1 : firstPlanStart.Year;
        return Enumerable.Range(first, Math.Max(0, localNow.Year - first));
    }
}
