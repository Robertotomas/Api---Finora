using Finora.Infrastructure.Services;

namespace Finora.Api.Services;

/// <summary>Executa as tarefas da <see cref="BackgroundTaskQueue"/> (ex.: emails), algumas em paralelo.</summary>
public class BackgroundTaskHostedService : BackgroundService
{
    // Mais do que um, para um email em nova tentativa não atrasar os seguintes.
    private const int Workers = 3;

    private readonly BackgroundTaskQueue _queue;
    private readonly IServiceScopeFactory _scopeFactory;

    public BackgroundTaskHostedService(BackgroundTaskQueue queue, IServiceScopeFactory scopeFactory)
    {
        _queue = queue;
        _scopeFactory = scopeFactory;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        => Task.WhenAll(Enumerable.Range(0, Workers).Select(_ => _queue.ProcessAsync(RunInScopeAsync, stoppingToken)));

    /// <summary>Ao desligar (ex.: deploy), acaba o que está na fila antes de parar, dentro do tempo do host.</summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _queue.Complete();
        if (ExecuteTask is { } running)
            await Task.WhenAny(running, Task.Delay(Timeout.Infinite, cancellationToken));

        await base.StopAsync(cancellationToken);
    }

    private async Task RunInScopeAsync(Func<IServiceProvider, CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        await work(scope.ServiceProvider, cancellationToken);
    }
}
