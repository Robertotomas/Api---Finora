using Finora.Domain.Enums;

namespace Finora.Application.DTOs.Investment;

public record InvestmentHoldingDto
{
    public Guid Id { get; init; }
    public Guid HouseholdId { get; init; }
    public string Symbol { get; init; } = string.Empty;
    public string Exchange { get; init; } = string.Empty;
    public string ProviderSymbol { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Currency { get; init; } = "EUR";
    public InstrumentType Type { get; init; }
    public string? LogoDomain { get; init; }

    /// <summary>Quantidade líquida (compras − vendas), calculada das transações.</summary>
    public decimal Quantity { get; init; }

    /// <summary>Custo médio por unidade (das compras, incl. comissões), na moeda do instrumento.</summary>
    public decimal AverageCost { get; init; }

    /// <summary>Preço atual em cache (na moeda do instrumento). Null se ainda não foi obtido.</summary>
    public decimal? CurrentPrice { get; init; }
    /// <summary>Moeda da cotação (CurrentPrice/PreviousClose); pode diferir da moeda do extrato.</summary>
    public string PriceCurrency { get; init; } = "EUR";
    public DateTime? PriceAsOf { get; init; }

    /// <summary>Valores já convertidos para EUR (para o património).</summary>
    public decimal InvestedEur { get; init; }
    public decimal? CurrentValueEur { get; init; }
    public decimal? ReturnEur { get; init; }
    public decimal? ReturnPct { get; init; }

    /// <summary>Fecho da sessão anterior (moeda do instrumento). Null se desconhecido.</summary>
    public decimal? PreviousClose { get; init; }

    /// <summary>Variação de hoje (EUR) da quantidade detida = qtd × (preço − fecho anterior) × câmbio. Null se desconhecida.</summary>
    public decimal? DayChangeEur { get; init; }
    public decimal? DayChangePct { get; init; }

    /// <summary>Ganho realizado (EUR) nas vendas, pelo custo médio ponderado à data de cada venda.</summary>
    public decimal RealizedGainEur { get; init; }

    /// <summary>Custo (EUR) das unidades vendidas — base para a % realizada.</summary>
    public decimal RealizedCostEur { get; init; }

    /// <summary>Dividendos líquidos recebidos (EUR).</summary>
    public decimal DividendsEur { get; init; }

    /// <summary>Retorno total (EUR) = não realizado + realizado + dividendos. Null se a posição está aberta sem cotação.</summary>
    public decimal? TotalReturnEur { get; init; }

    /// <summary>Retorno total em % do total gasto em compras.</summary>
    public decimal? TotalReturnPct { get; init; }

    public IReadOnlyList<InvestmentTransactionDto> Transactions { get; init; } = Array.Empty<InvestmentTransactionDto>();
}
