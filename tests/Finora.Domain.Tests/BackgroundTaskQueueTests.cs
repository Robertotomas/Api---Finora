using Finora.Infrastructure.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Finora.Domain.Tests;

public class BackgroundTaskQueueTests
{
    private sealed class NoServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private static BackgroundTaskQueue Create(int capacity = 10, int retries = 2)
        => new(NullLogger<BackgroundTaskQueue>.Instance, capacity, Enumerable.Repeat(TimeSpan.Zero, retries).ToList());

    /// <summary>Encerra a fila e processa o que lá está até esvaziar.</summary>
    private static Task DrainAsync(BackgroundTaskQueue queue)
    {
        queue.Complete();
        return queue.ProcessAsync((work, ct) => work(new NoServices(), ct), CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Runs_everything_already_queued_even_after_complete()
    {
        var queue = Create();
        var ran = new List<int>();
        for (var i = 1; i <= 3; i++)
        {
            var n = i;
            Assert.True(queue.TryEnqueue("t", (_, _) => { ran.Add(n); return Task.CompletedTask; }));
        }

        await DrainAsync(queue);

        Assert.Equal([1, 2, 3], ran);
    }

    [Fact]
    public async Task Retries_until_success()
    {
        var queue = Create();
        var attempts = 0;
        queue.TryEnqueue("t", (_, _) => ++attempts < 3 ? throw new InvalidOperationException() : Task.CompletedTask);

        await DrainAsync(queue);

        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task Gives_up_after_the_retries_and_moves_on_to_the_next_task()
    {
        var queue = Create();
        var attempts = 0;
        var nextRan = false;
        queue.TryEnqueue("falha sempre", (_, _) => { attempts++; throw new InvalidOperationException(); });
        queue.TryEnqueue("seguinte", (_, _) => { nextRan = true; return Task.CompletedTask; });

        await DrainAsync(queue);

        Assert.Equal(3, attempts);
        Assert.True(nextRan);
    }

    [Fact]
    public void Refuses_when_full_or_completed()
    {
        var queue = Create(capacity: 1);
        Assert.True(queue.TryEnqueue("t", (_, _) => Task.CompletedTask));
        Assert.False(queue.TryEnqueue("t", (_, _) => Task.CompletedTask));

        var closed = Create();
        closed.Complete();
        Assert.False(closed.TryEnqueue("t", (_, _) => Task.CompletedTask));
    }
}
