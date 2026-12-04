using System.ComponentModel.DataAnnotations;
using Finora.Domain.Enums;

namespace Finora.Application.DTOs.RecurringTransaction;

public record UpdateRecurringTransactionRequest
{
    [Required]
    public Guid AccountId { get; init; }

    [Required]
    public TransactionType Type { get; init; }

    [Required]
    public TransactionCategory Category { get; init; }

    public decimal Amount { get; init; }

    [MaxLength(500)]
    public string? Description { get; init; }

    public TransactionEntityType EntityType { get; init; } = TransactionEntityType.Entity;

    [MaxLength(200)]
    public string? EntityName { get; init; }

    public Guid? DestinationAccountId { get; init; }

    public Guid? ResponsibleUserId { get; init; }

    public int Frequency { get; init; }

    [Range(1, 12)]
    public int? AnnualMonth { get; init; }

    /// <summary>Dia do mês (1-31) em que acontece; nos meses mais curtos, o último dia. Null = dia 1.</summary>
    [Range(1, 31)]
    public int? DayOfMonth { get; init; }

    /// <summary>
    /// "Aplicar a partir de" (ano/mês). Com valores, uma alteração FINANCEIRA divide a recorrente:
    /// os meses anteriores mantêm os valores antigos e os novos valem desde este mês. Null (ou o mês
    /// em que começou) = altera todos os meses, como antes (corrigir um erro).
    /// Alterações só de nome/entidade aplicam-se sempre a todas as versões.
    /// </summary>
    [Range(2000, 2200)]
    public int? ApplyFromYear { get; init; }

    [Range(1, 12)]
    public int? ApplyFromMonth { get; init; }
}
