using Finora.Domain.Entities;

namespace Finora.Domain.Tests;

public class SavingsObjectiveNoticeTests
{
    private static readonly DateTime Now = new(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc);

    private static SavingsObjective Goal(decimal target, int? percent, decimal pool)
    {
        var goal = new SavingsObjective();
        goal.SetTarget(target, percent, pool, Now);
        return goal;
    }

    [Theory]
    [InlineData(799.99, false)]
    [InlineData(800, true)]
    [InlineData(5000, true)]
    public void ReachesTheChosenPercent(decimal pool, bool expected) =>
        Assert.Equal(expected, Goal(1000m, 80, 0m).HasReachedNotice(pool));

    [Fact]
    public void WithoutPercentNeverNotifies() =>
        Assert.False(Goal(1000m, null, 0m).HasReachedNotice(5000m));

    [Fact]
    public void AlreadyReachedWhenChosenIsNotAnnounced()
    {
        Assert.Equal(Now, Goal(1000m, 80, 900m).NoticeHandledAt);
        Assert.Null(Goal(1000m, 80, 500m).NoticeHandledAt);
    }

    [Fact]
    public void ChangingPercentOrTargetRearmsTheNotice()
    {
        var goal = Goal(1000m, 80, 900m);
        goal.SetTarget(1000m, 100, 900m, Now);
        Assert.Null(goal.NoticeHandledAt);

        goal = Goal(1000m, 80, 900m);
        goal.SetTarget(2000m, 80, 900m, Now);
        Assert.Null(goal.NoticeHandledAt);
    }

    [Fact]
    public void SavingWithoutChangesKeepsTheState()
    {
        var sent = Goal(1000m, 80, 900m);
        sent.SetTarget(1000m, 80, 100m, Now.AddDays(1)); // a poupança desceu: não volta a avisar
        Assert.Equal(Now, sent.NoticeHandledAt);

        var waiting = Goal(1000m, 80, 100m);
        waiting.SetTarget(1000m, 80, 900m, Now); // atingido, mas o aviso ainda não saiu
        Assert.Null(waiting.NoticeHandledAt);
    }
}
