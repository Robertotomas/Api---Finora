using Finora.Domain.Entities;
using Finora.Domain.Enums;

namespace Finora.Domain.Tests;

/// <summary>Espelhado no frontend (src/types/reminder.spec.ts).</summary>
public class CalendarReminderTests
{
    [Theory]
    // Uma vez
    [InlineData("2027-01-31", ReminderRepeat.Never, "2027-01-31", true)]
    [InlineData("2027-01-31", ReminderRepeat.Never, "2027-02-28", false)]
    // Mensal: nunca antes da primeira data; último dia nos meses curtos
    [InlineData("2027-01-31", ReminderRepeat.Monthly, "2026-12-31", false)]
    [InlineData("2027-01-31", ReminderRepeat.Monthly, "2027-02-28", true)]
    [InlineData("2027-01-31", ReminderRepeat.Monthly, "2027-04-30", true)]
    [InlineData("2027-01-31", ReminderRepeat.Monthly, "2027-03-30", false)]
    [InlineData("2027-01-15", ReminderRepeat.Monthly, "2027-02-15", true)]
    // Anual, incluindo 29 de fevereiro
    [InlineData("2028-02-29", ReminderRepeat.Annual, "2029-02-28", true)]
    [InlineData("2028-02-29", ReminderRepeat.Annual, "2032-02-28", false)]
    [InlineData("2028-02-29", ReminderRepeat.Annual, "2032-02-29", true)]
    [InlineData("2027-05-10", ReminderRepeat.Annual, "2028-06-10", false)]
    public void OccursOn(string date, ReminderRepeat repeat, string day, bool expected)
    {
        var reminder = new CalendarReminder { Date = DateOnly.Parse(date), Repeat = repeat };
        Assert.Equal(expected, reminder.OccursOn(DateOnly.Parse(day)));
    }

    [Theory]
    [InlineData("2027-01-10", 0, 0)]
    [InlineData("2027-01-09", 0, null)]  // só no próprio dia
    [InlineData("2027-01-09", 1, 1)]
    [InlineData("2027-01-08", 1, null)]
    [InlineData("2027-01-03", 7, 7)]
    [InlineData("2027-01-06", 7, 4)]     // criado ou recuperado a meio do prazo: avisa já
    [InlineData("2027-01-10", 7, 0)]
    [InlineData("2027-01-11", 7, null)]  // já passou e não se repete
    public void NoticeOn(string today, int daysBefore, int? expected)
    {
        var reminder = new CalendarReminder { Date = new DateOnly(2027, 1, 10), NotifyDaysBefore = daysBefore };
        Assert.Equal(expected, reminder.NoticeOn(DateOnly.Parse(today)));
    }

    [Fact]
    public void NoticeOn_FollowsTheRepetition_AcrossTheMonthEnd()
    {
        var reminder = new CalendarReminder { Date = new DateOnly(2027, 1, 31), Repeat = ReminderRepeat.Monthly, NotifyDaysBefore = 3 };
        Assert.Equal(3, reminder.NoticeOn(new DateOnly(2027, 2, 25)));  // 28 de fevereiro
        Assert.Equal(1, reminder.NoticeOn(new DateOnly(2027, 4, 29)));  // 30 de abril
    }
}
