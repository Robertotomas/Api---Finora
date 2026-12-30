namespace Finora.Application.Interfaces;

/// <summary>
/// As recorrentes são só dos planos pagos: no Free ficam em pausa a partir do mês seguinte (o histórico fica
/// igual) e são retomadas quando o agregado volta a um plano pago.
/// </summary>
public interface IRecurringPlanPauseService
{
    /// <summary>Acerta as recorrentes com o plano atual. Pode ser repetido: sem nada a mudar, não faz nada.</summary>
    Task SyncAsync(Guid householdId, CancellationToken cancellationToken = default);
}
