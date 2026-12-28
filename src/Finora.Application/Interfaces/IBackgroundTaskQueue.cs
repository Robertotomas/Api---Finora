namespace Finora.Application.Interfaces;

/// <summary>
/// Fila em memória para trabalho curto que não deve fazer o pedido HTTP esperar (ex.: envio de emails).
/// Cada tarefa corre num scope de DI próprio — resolver os serviços a partir do <see cref="IServiceProvider"/>
/// recebido, nunca capturar os do pedido. O que estiver na fila perde-se se o processo morrer.
/// </summary>
public interface IBackgroundTaskQueue
{
    /// <summary>
    /// Põe a tarefa na fila sem bloquear. Devolve <c>false</c> se a fila estiver cheia ou a encerrar
    /// (quem chama deve então executar o trabalho diretamente).
    /// </summary>
    /// <param name="description">Texto para os logs. Não incluir dados pessoais nem tokens.</param>
    bool TryEnqueue(string description, Func<IServiceProvider, CancellationToken, Task> work);
}
