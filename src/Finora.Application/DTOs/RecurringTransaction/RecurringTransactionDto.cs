using Finora.Domain.Enums;

namespace Finora.Application.DTOs.RecurringTransaction;

public record RecurringTransactionDto
{
    public Guid Id { get; init; }
    public Guid AccountId { get; init; }
    public Guid HouseholdId { get; init; }
    public TransactionType Type { get; init; }
    public TransactionCategory Category { get; init; }
    public decimal Amount { get; init; }
    public string? Description { get; init; }
    public TransactionEntityType EntityType { get; init; }
    public string? EntityName { get; init; }
    public Guid? DestinationAccountId { get; init; }
    public Guid? ResponsibleUserId { get; init; }
    public int Frequency { get; init; }
    public int? AnnualMonth { get; init; }
    public int? DayOfMonth { get; init; }
    public int StartMonth { get; init; }
    public int StartYear { get; init; }
    public int? EndMonth { get; init; }
    public int? EndYear { get; init; }
    /// <summary>Série de versões (o próprio Id se nunca foi dividida). Ver "Histórico de valores".</summary>
    public Guid SeriesId { get; init; }
}
