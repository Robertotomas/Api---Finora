using Finora.Application.Exceptions;
using Finora.Infrastructure.Services;

namespace Finora.Domain.Tests;

public class RenderGateTests
{
    [Fact]
    public async Task Never_runs_more_than_one_at_a_time()
    {
        var gate = new RenderGate(1);
        int running = 0, peak = 0;

        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(i => gate.RunAsync(async () =>
        {
            peak = Math.Max(peak, Interlocked.Increment(ref running));
            await Task.Delay(10);
            Interlocked.Decrement(ref running);
            return i;
        }, maxWait: null, CancellationToken.None)));

        Assert.Equal(1, peak);
        Assert.Equal([0, 1, 2, 3, 4], results);
    }

    [Fact]
    public async Task Throws_busy_when_the_wait_runs_out_and_recovers_afterwards()
    {
        var gate = new RenderGate(1);
        var release = new TaskCompletionSource<int>();
        var first = gate.RunAsync(() => release.Task, null, CancellationToken.None);

        await Assert.ThrowsAsync<ReportRendererBusyException>(
            () => gate.RunAsync(() => Task.FromResult(2), TimeSpan.FromMilliseconds(20), CancellationToken.None));

        release.SetResult(1);
        Assert.Equal(1, await first);
        Assert.Equal(3, await gate.RunAsync(() => Task.FromResult(3), TimeSpan.FromSeconds(1), CancellationToken.None));
    }

    [Fact]
    public async Task Frees_the_slot_when_the_render_fails()
    {
        var gate = new RenderGate(1);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => gate.RunAsync<int>(() => throw new InvalidOperationException(), null, CancellationToken.None));

        Assert.Equal(1, await gate.RunAsync(() => Task.FromResult(1), TimeSpan.FromSeconds(1), CancellationToken.None));
    }
}
