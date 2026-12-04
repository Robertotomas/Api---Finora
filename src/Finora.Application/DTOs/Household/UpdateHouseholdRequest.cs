using System.ComponentModel.DataAnnotations;
using Finora.Domain.Enums;

namespace Finora.Application.DTOs.Household;

public record UpdateHouseholdRequest
{
    /// <summary>
    /// Ignorado. Mantido só para compatibilidade com clientes que ainda o enviam: o tipo do agregado
    /// é gerido pelo servidor (convites / sair do casal) e nunca é alterado por este pedido.
    /// </summary>
    public HouseholdType? Type { get; init; }

    [Required]
    [MaxLength(200)]
    public string Name { get; init; } = string.Empty;
}
