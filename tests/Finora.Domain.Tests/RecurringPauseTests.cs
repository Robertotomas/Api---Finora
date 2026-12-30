using Finora.Domain.Entities;

namespace Finora.Domain.Tests;

public class RecurringPauseTests
{
    private static readonly DateTime Now = new(2027, 6, 20, 0, 0, 0, DateTimeKind.Utc);
    private static DateOnly D(int y, int m, int d) => new(y, m, d);
    private static RecurringTransaction Rec(int day = 5, int startMonth = 1) =>
        new() { Id = Guid.NewGuid(), Amount = 650, Description = "Renda", DayOfMonth = day, StartYear = 2027, StartMonth = startMonth };

    [Fact]
    public void Pause_CountsTheCurrentMonth_AndStopsInTheNext()
    {
        var r = Rec();
        r.PauseAfter(D(2027, 6, 20), Now);
        Assert.True(r.PausedByPlan);
        Assert.True(r.IsActiveInMonth(2027, 6));
        Assert.False(r.IsActiveInMonth(2027, 7));
    }

    [Fact]
    public void Pause_InDecember_StopsInJanuary()
    {
        var r = Rec();
        r.PauseAfter(D(2027, 12, 31), Now);
        Assert.Equal((2028, 1), (r.EndYear!.Value, r.EndMonth!.Value));
    }

    [Fact]
    public void Resume_BeforeThePauseTookEffect_LeavesNoTrace()
    {
        var r = Rec();
        r.PauseAfter(D(2027, 6, 20), Now);
        Assert.Null(r.Resume(D(2027, 6, 25), Now));
        Assert.Null(r.EndYear);
        Assert.False(r.PausedByPlan);
    }

    [Fact]
    public void Resume_Later_KeepsTheGap()
    {
        var r = Rec(day: 25);
        r.PauseAfter(D(2027, 6, 20), Now);
        var next = r.Resume(D(2027, 9, 10), Now)!;

        Assert.Equal((650m, "Renda", r.Id), (next.Amount, next.Description, next.SeriesId));
        Assert.False(r.IsActiveInMonth(2027, 8));
        Assert.False(next.IsActiveInMonth(2027, 8));
        Assert.False(r.IsActiveInMonth(2027, 9)); // não conta a dobrar
        Assert.True(next.IsActiveInMonth(2027, 9));
        Assert.False(r.PausedByPlan || next.PausedByPlan);
    }

    [Theory]
    [InlineData(9, false)]  // o dia 10 ainda não chegou → recomeça este mês
    [InlineData(10, true)]  // já passou: esse pagamento foi registado à mão (ou não aconteceu)
    [InlineData(28, true)]
    public void Resume_SkipsThisMonth_IfThePaymentDayPassed(int today, bool nextMonth)
    {
        var r = Rec(day: 10);
        r.PauseAfter(D(2027, 6, 20), Now);
        Assert.Equal(nextMonth ? 10 : 9, r.Resume(D(2027, 9, today), Now)!.StartMonth);
    }

    [Fact]
    public void Resume_InTheMonthItStopped_BeforeThePaymentDay_JustContinues()
    {
        var r = Rec(day: 10);
        r.PauseAfter(D(2027, 6, 20), Now);
        Assert.Null(r.Resume(D(2027, 7, 3), Now));
        Assert.Null(r.EndYear);
    }

    [Fact]
    public void RecurringThatNeverCounted_IsMoved_NotDuplicated()
    {
        var r = Rec(day: 25, startMonth: 7); // começava só no mês seguinte
        r.PauseAfter(D(2027, 6, 20), Now);
        Assert.False(r.IsActiveInMonth(2027, 7));
        Assert.Null(r.Resume(D(2027, 9, 10), Now));
        Assert.Equal((9, (int?)null), (r.StartMonth, r.EndYear));
    }

    [Fact]
    public void PauseAndResumeTwice_StaysInTheSameSeries()
    {
        var first = Rec(day: 25);
        first.PauseAfter(D(2027, 3, 1), Now);
        var second = first.Resume(D(2027, 5, 1), Now)!;
        second.PauseAfter(D(2027, 6, 1), Now);
        var third = second.Resume(D(2027, 8, 1), Now)!;
        Assert.Equal(first.Id, third.SeriesId);
        var active = Enumerable.Range(1, 12).Where(m => new[] { first, second, third }.Count(r => r.IsActiveInMonth(2027, m)) == 1);
        Assert.Equal([1, 2, 3, 5, 6, 8, 9, 10, 11, 12], active);
    }
}
