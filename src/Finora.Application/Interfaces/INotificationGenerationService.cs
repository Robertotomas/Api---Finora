namespace Finora.Application.Interfaces;

public interface INotificationGenerationService
{
    Task GeneratePendingNotificationsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Plano Couple ativo e ainda sozinho: lembra (uma vez por subscrição) de convidar o parceiro. Não faz nada
    /// se já houver um convite pendente ou se já tiver havido um parceiro.
    /// </summary>
    Task RemindCoupleInviteAsync(Guid householdId, CancellationToken cancellationToken = default);
}
