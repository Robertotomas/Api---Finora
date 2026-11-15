using Finora.Domain.Common;

namespace Finora.Domain.Entities;

/// <summary>
/// Dividendo recebido de uma posição (ação/ETF), a nível do agregado. Não move dinheiro em contas —
/// entra na corretora e conta só para o retorno total dos investimentos. Montantes na
/// <see cref="Currency"/>; <see cref="FxRateToEur"/> converte para EUR (1 se EUR).
/// </summary>
public class InvestmentDividend : BaseEntity
{
    public Guid HouseholdId { get; set; }
    public Household Household { get; set; } = null!;

    /// <summary>Posição a que pertence (null se a posição foi eliminada ou não foi encontrada no import).</summary>
    public Guid? HoldingId { get; set; }
    public InvestmentHolding? Holding { get; set; }

    /// <summary>Símbolo do instrumento (ex.: "VUAA.DE"), guardado mesmo sem posição associada.</summary>
    public string Symbol { get; set; } = string.Empty;

    /// <summary>Data do pagamento (UTC).</summary>
    public DateTime Date { get; set; }

    /// <summary>Montante bruto (antes de retenção na fonte).</summary>
    public decimal AmountGross { get; set; }

    /// <summary>Imposto retido na fonte (positivo).</summary>
    public decimal WithholdingTax { get; set; }

    /// <summary>Montante líquido recebido = bruto − retenção.</summary>
    public decimal AmountNet { get; set; }

    public string Currency { get; set; } = "EUR";

    /// <summary>Câmbio moeda → EUR à data do pagamento. 1 se EUR.</summary>
    public decimal FxRateToEur { get; set; } = 1m;

    /// <summary>Chave estável de origem (ex.: "xtb:{id}") para deduplicação em reimportações. Null = manual.</summary>
    public string? ExternalId { get; set; }

    /// <summary>Líquido em EUR.</summary>
    public decimal NetEur => AmountNet * FxRateToEur;
}
