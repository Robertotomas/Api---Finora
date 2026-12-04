using Finora.Domain.Entities;
using Finora.Domain.Enums;
using Xunit;

namespace Finora.Domain.Tests;

/// <summary>
/// "Alterar a partir de um mês": dividir a recorrente mantém os meses anteriores com os valores
/// antigos e a versão nova começa no mês escolhido, sem sobreposição (fim exclusivo).
/// </summary>
public class RecurringSplitTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    private static RecurringTransaction Salary(int startYear = 2026, int startMonth = 1, int? endYear = null, int? endMonth = null) => new()
    {
        Id = Guid.NewGuid(),
        HouseholdId = Guid.NewGuid(),
        AccountId = Guid.NewGuid(),
        Type = TransactionType.Income,
        Category = TransactionCategory.Salary,
        Amount = 1200m,
        Description = "Salário",
        Frequency = RecurringFrequency.Monthly,
        DayOfMonth = 25,
        StartYear = startYear,
        StartMonth = startMonth,
        EndYear = endYear,
        EndMonth = endMonth
    };

    [Fact]
    public void SplitAt_AntigaTerminaNoMes_NovaComecaNoMes_SemSobreposicao()
    {
        var old = Salary();
        var next = old.SplitAt(2026, 12, Now);
        next.Amount = 1400m;

        Assert.Equal((2026, 12), (old.EndYear, old.EndMonth));
        Assert.Equal((2026, 12), (next.StartYear, next.StartMonth));
        Assert.Null(next.EndYear);

        // Cada mês é contado por exatamente uma versão.
        for (var m = 1; m <= 12; m++)
        {
            var active = new[] { old, next }.Where(v => v.IsActiveInMonth(2026, m)).ToList();
            Assert.Single(active);
            Assert.Equal(m < 12 ? 1200m : 1400m, active[0].AmountForMonth(m));
        }
        Assert.True(next.IsActiveInMonth(2027, 6));
        Assert.False(old.IsActiveInMonth(2027, 6));
    }

    [Fact]
    public void SplitAt_MantemASerie()
    {
        var old = Salary();
        var v2 = old.SplitAt(2026, 6, Now);
        var v3 = v2.SplitAt(2026, 10, Now);

        Assert.Equal(old.Id, old.EffectiveSeriesId);
        Assert.Equal(old.Id, v2.SeriesId);
        Assert.Equal(old.Id, v3.SeriesId);
        Assert.NotEqual(v2.Id, v3.Id);
    }

    [Fact]
    public void SplitAt_NovaHerdaOFimOriginal()
    {
        var old = Salary(endYear: 2027, endMonth: 3);
        var next = old.SplitAt(2026, 12, Now);
        Assert.Equal((2027, 3), (next.EndYear, next.EndMonth));
        Assert.Equal((2026, 12), (old.EndYear, old.EndMonth));
    }

    [Theory]
    [InlineData(2026, 1)]  // começou neste mês: nada a proteger → altera tudo
    [InlineData(2025, 12)] // antes de começar
    [InlineData(2027, 5)]  // já terminou (fim exclusivo em 2027-03)
    public void CanSplitAt_Falso_QuandoNaoHaPassadoOuJaTerminou(int year, int month)
    {
        var r = Salary(endYear: 2027, endMonth: 3);
        Assert.False(r.CanSplitAt(year, month));
        Assert.Throws<InvalidOperationException>(() => r.SplitAt(year, month, Now));
    }

    [Fact]
    public void CanSplitAt_Verdadeiro_NoMeioDaVida()
    {
        Assert.True(Salary().CanSplitAt(2026, 12));
        Assert.True(Salary().CanSplitAt(2026, 2));
    }
}
