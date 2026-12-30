using Finora.Application.DTOs.TaxDates;

namespace Finora.Application.Interfaces;

public interface ITaxDateService
{
    Task<IReadOnlyList<TaxDateDto>> GetAllAsync(CancellationToken ct = default);

    // Só para o /admin
    Task<IReadOnlyList<AdminTaxDateDto>> ListForAdminAsync(CancellationToken ct = default);
    /// <summary><paramref name="id"/> null = criar. Devolve null se não existir.</summary>
    Task<AdminTaxDateDto?> SaveAsync(Guid? id, SaveTaxDateRequest request, CancellationToken ct = default);
    Task<bool> DeleteAsync(Guid id, CancellationToken ct = default);
}
