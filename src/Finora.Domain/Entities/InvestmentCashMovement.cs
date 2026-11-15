using Finora.Domain.Common;

namespace Finora.Domain.Entities;

/// <summary>
/// Outro movimento de caixa da conta da corretora que não é depósito, negócio nem dividendo:
/// juros sobre fundos livres (e o respetivo imposto), taxas (ex.: SEC fee), spinoffs, ajustes…
/// Não conta como "Depósitos" nem para o retorno das posições — só para os <b>Fundos livres</b>
/// (dinheiro parado na corretora) e, por isso, para o Património. <see cref="Amount"/> tem sinal
/// (+ entrada, − saída).
/// </summary>
public class InvestmentCashMovement : BaseEntity
{
    public Guid HouseholdId { get; set; }
    public Household Household { get; set; } = null!;

    /// <summary>Data do movimento (UTC).</summary>
    public DateTime Date { get; set; }

    /// <summary>Montante na moeda da conta; positivo = entrada, negativo = saída.</summary>
    public decimal Amount { get; set; }

    public string Currency { get; set; } = "EUR";

    /// <summary>Tipo: "interest" | "fee" | "spinoff" | "other".</summary>
    public string Kind { get; set; } = "other";

    /// <summary>Descrição original do extrato (ex.: "Free funds interest").</summary>
    public string? Description { get; set; }

    /// <summary>Chave estável (ex.: "xtb:{id}") para deduplicação em reimportações.</summary>
    public string? ExternalId { get; set; }
}
