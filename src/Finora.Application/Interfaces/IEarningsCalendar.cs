namespace Finora.Application.Interfaces;

/// <summary>Próxima apresentação de resultados de uma empresa. <c>Estimated</c>: a data ainda não está confirmada.</summary>
public record EarningsDate(DateOnly Date, bool Estimated);

public interface IEarningsCalendar
{
    /// <summary>Próximos resultados por símbolo Yahoo. Símbolos sem data (ETFs, falhas) são omitidos.</summary>
    Task<IReadOnlyDictionary<string, EarningsDate>> GetNextAsync(IEnumerable<string> providerSymbols, CancellationToken ct = default);
}
