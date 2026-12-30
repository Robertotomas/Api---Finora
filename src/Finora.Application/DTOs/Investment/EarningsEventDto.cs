namespace Finora.Application.DTOs.Investment;

/// <summary>Dia em que uma empresa em carteira apresenta resultados.</summary>
public record EarningsEventDto(Guid HoldingId, string Name, DateOnly Date, bool Estimated);
