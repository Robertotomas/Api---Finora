using Finora.Application.DTOs.Admin;

namespace Finora.Application.Interfaces;

public interface IAdminStatsService
{
    Task<AdminStatsDto> GetAsync(CancellationToken ct = default);
    Task<AdminHealthDto> GetHealthAsync(CancellationToken ct = default);
    /// <summary>Lido do Stripe (cache de 10 min). Null se o Stripe não estiver configurado.</summary>
    Task<AdminRevenueDto?> GetRevenueAsync(CancellationToken ct = default);
}
