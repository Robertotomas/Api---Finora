using Finora.Domain.Entities;
using Xunit;

namespace Finora.Domain.Tests;

/// <summary>
/// Dia do mês das recorrentes: nos meses mais curtos acontece no último dia; no mês corrente
/// só conta para o saldo a partir desse dia. Espelho no frontend: recurringDayInMonth.
/// </summary>
public class RecurringDayOfMonthTests
{
    private static RecurringTransaction R(int? day) => new() { DayOfMonth = day };

    [Theory]
    [InlineData(31, 2026, 1, 31)]  // janeiro tem 31
    [InlineData(31, 2026, 4, 30)]  // abril → último dia
    [InlineData(31, 2026, 2, 28)]  // fevereiro normal
    [InlineData(31, 2028, 2, 29)]  // fevereiro bissexto
    [InlineData(30, 2026, 2, 28)]
    [InlineData(29, 2026, 2, 28)]
    [InlineData(29, 2028, 2, 29)]
    [InlineData(30, 2026, 11, 30)]
    [InlineData(15, 2026, 2, 15)]  // dias ≤ 28 nunca mudam
    [InlineData(1, 2026, 6, 1)]
    public void DayInMonth_ClampsToLastDayOfShortMonths(int day, int year, int month, int expected)
        => Assert.Equal(expected, R(day).DayInMonth(year, month));

    [Fact]
    public void DayInMonth_NullOrInvalid_IsDayOne()
    {
        Assert.Equal(1, R(null).DayInMonth(2026, 5));
        Assert.Equal(1, R(0).DayInMonth(2026, 5));
        Assert.Equal(1, R(40).DayInMonth(2026, 5));
    }

    [Fact]
    public void HasOccurredByDay_CurrentMonth_OnlyFromTheDay()
    {
        var salary = R(25);
        Assert.False(salary.HasOccurredByDay(2026, 11, new DateOnly(2026, 11, 24)));
        Assert.True(salary.HasOccurredByDay(2026, 11, new DateOnly(2026, 11, 25)));
        Assert.True(salary.HasOccurredByDay(2026, 11, new DateOnly(2026, 11, 30)));
    }

    [Fact]
    public void HasOccurredByDay_PastMonthsCount_FutureDoNot()
    {
        var r = R(31);
        Assert.True(r.HasOccurredByDay(2026, 10, new DateOnly(2026, 11, 1)));
        Assert.True(r.HasOccurredByDay(2025, 12, new DateOnly(2026, 1, 1)));
        Assert.False(r.HasOccurredByDay(2026, 12, new DateOnly(2026, 11, 30)));
    }

    [Fact]
    public void HasOccurredByDay_Day31InShortMonth_HappensOnLastDay()
    {
        // Dia 31 em fevereiro de 2026 → 28: aparece no dia 28, não "nunca".
        var r = R(31);
        Assert.False(r.HasOccurredByDay(2026, 2, new DateOnly(2026, 2, 27)));
        Assert.True(r.HasOccurredByDay(2026, 2, new DateOnly(2026, 2, 28)));
    }

    [Fact]
    public void HasOccurredByDay_LegacyNull_CountsFromDayOne()
        => Assert.True(R(null).HasOccurredByDay(2026, 11, new DateOnly(2026, 11, 1)));
}
