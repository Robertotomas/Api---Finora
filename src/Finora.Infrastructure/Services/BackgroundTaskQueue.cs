using System.Threading.Channels;
using Finora.Application.Interfaces;
using Microsoft.Extensions.Logging;

namespace Finora.Infrastructure.Services;

/// <summary>Implementação de <see cref="IBackgroundTaskQueue"/> (singleton), com novas tentativas.</summary>
public sealed class BackgroundTaskQueue : IBackgroundTaskQueue
{
    public const int DefaultCapacity = 500;

    /// <summary>Espera antes de cada nova tentativa (1.ª execução + 2 tentativas).</summary>
    public static readonly IReadOnlyList<TimeSpan> DefaultRetryDelays = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10)];

    private static readonly AsyncLocal<bool> RetryAhead = new();

    /// <summary>true dentro de uma tarefa que, se falhar agora, volta a ser tentada (a falha ainda não é definitiva).</summary>
    public static bool WillRetry => RetryAhead.Value;

    private sealed record WorkItem(string Description, Func<IServiceProvider, CancellationToken, Task> Work);

    private readonly Channel<WorkItem> _channel;
    private readonly IReadOnlyList<TimeSpan> _retryDelays;
    private readonly ILogger<BackgroundTaskQueue> _logger;

    public BackgroundTaskQueue(ILogger<BackgroundTaskQueue> logger)
        : this(logger, DefaultCapacity, DefaultRetryDelays)
    {
    }

    public BackgroundTaskQueue(ILogger<BackgroundTaskQueue> logger, int capacity, IReadOnlyList<TimeSpan> retryDelays)
    {
        _logger = logger;
        _retryDelays = retryDelays;
        // FullMode.Wait: com a fila cheia o TryWrite devolve false (não descarta nada em silêncio).
        _channel = Channel.CreateBounded<WorkItem>(new BoundedChannelOptions(capacity) { FullMode = BoundedChannelFullMode.Wait });
    }

    public bool TryEnqueue(string description, Func<IServiceProvider, CancellationToken, Task> work)
        => _channel.Writer.TryWrite(new WorkItem(description, work));

    /// <summary>Deixa de aceitar tarefas; as que já estão na fila ainda são executadas.</summary>
    public void Complete() => _channel.Writer.TryComplete();

    /// <summary>Consome a fila até ela ser encerrada e esvaziar (ou o token ser cancelado).</summary>
    /// <param name="runInScope">Executa a tarefa num scope de DI novo.</param>
    public async Task ProcessAsync(
        Func<Func<IServiceProvider, CancellationToken, Task>, CancellationToken, Task> runInScope,
        CancellationToken cancellationToken)
    {
        await foreach (var item in _channel.Reader.ReadAllAsync(cancellationToken))
            await ExecuteAsync(item, runInScope, cancellationToken);
    }

    private async Task ExecuteAsync(
        WorkItem item,
        Func<Func<IServiceProvider, CancellationToken, Task>, CancellationToken, Task> runInScope,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            RetryAhead.Value = attempt < _retryDelays.Count;
            try
            {
                await runInScope(item.Work, cancellationToken);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (attempt < _retryDelays.Count)
            {
                _logger.LogWarning(ex, "Tarefa em segundo plano \"{Description}\" falhou (tentativa {Attempt}); nova tentativa em {Delay}.",
                    item.Description, attempt + 1, _retryDelays[attempt]);
                await Task.Delay(_retryDelays[attempt], cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Tarefa em segundo plano \"{Description}\" falhou definitivamente após {Attempts} tentativas.",
                    item.Description, attempt + 1);
                return;
            }
        }
    }
}
