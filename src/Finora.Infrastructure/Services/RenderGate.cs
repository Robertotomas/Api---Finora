using Finora.Application.Exceptions;

namespace Finora.Infrastructure.Services;

/// <summary>
/// Limita quantos PDFs são gerados ao mesmo tempo em todo o servidor. Cada geração abre um Chromium
/// inteiro: vários em paralelo esgotam a memória (512 MB no Render) e deitam a API abaixo.
/// </summary>
public sealed class RenderGate
{
    /// <summary>Um PDF de cada vez (partilhado por todos os pedidos e pelo gerador mensal).</summary>
    public static RenderGate Shared { get; } = new(1);

    private readonly SemaphoreSlim _slots;

    public RenderGate(int maxConcurrent) => _slots = new SemaphoreSlim(maxConcurrent, maxConcurrent);

    /// <param name="maxWait">Espera máxima pela vez; <c>null</c> = sem limite (trabalho em segundo plano).</param>
    /// <exception cref="ReportRendererBusyException">Se a vez não chegar dentro de <paramref name="maxWait"/>.</exception>
    public async Task<T> RunAsync<T>(Func<Task<T>> render, TimeSpan? maxWait, CancellationToken cancellationToken)
    {
        if (!await _slots.WaitAsync(maxWait ?? Timeout.InfiniteTimeSpan, cancellationToken))
            throw new ReportRendererBusyException();

        try
        {
            return await render();
        }
        finally
        {
            _slots.Release();
        }
    }
}
