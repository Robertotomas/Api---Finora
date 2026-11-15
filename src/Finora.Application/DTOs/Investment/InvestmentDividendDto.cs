using System.ComponentModel.DataAnnotations;

namespace Finora.Application.DTOs.Investment;

/// <summary>Resumo dos dividendos do agregado (totais em EUR + lista).</summary>
public class InvestmentDividendsDto
{
    /// <summary>Total bruto (EUR).</summary>
    public decimal TotalGrossEur { get; set; }

    /// <summary>Total retido na fonte (EUR).</summary>
    public decimal TotalTaxEur { get; set; }

    /// <summary>Total líquido recebido (EUR) — o que conta para o retorno total.</summary>
    public decimal TotalNetEur { get; set; }

    public int Count { get; set; }

    /// <summary>Mais recente primeiro.</summary>
    public List<InvestmentDividendItemDto> Items { get; set; } = new();
}

public class InvestmentDividendItemDto
{
    public Guid Id { get; set; }
    public Guid? HoldingId { get; set; }
    public string Symbol { get; set; } = string.Empty;
    public DateTime Date { get; set; }
    public decimal AmountGross { get; set; }
    public decimal WithholdingTax { get; set; }
    public decimal AmountNet { get; set; }
    public string Currency { get; set; } = "EUR";
    public decimal FxRateToEur { get; set; } = 1m;
    public decimal GrossEur { get; set; }
    public decimal TaxEur { get; set; }
    public decimal NetEur { get; set; }
    /// <summary>"import" (do extrato) ou "manual".</summary>
    public string Source { get; set; } = "manual";
}

/// <summary>Adiciona/edita um dividendo à mão.</summary>
public record SaveDividendRequest
{
    [Required]
    public Guid HoldingId { get; init; }

    [Required]
    public DateTime Date { get; init; }

    [Range(0.000001, double.MaxValue, ErrorMessage = "O montante bruto tem de ser positivo.")]
    public decimal AmountGross { get; init; }

    [Range(0, double.MaxValue, ErrorMessage = "O imposto não pode ser negativo.")]
    public decimal WithholdingTax { get; init; }

    /// <summary>Moeda do dividendo (por defeito, a da posição).</summary>
    [MaxLength(8)]
    public string? Currency { get; init; }
}

/// <summary>Dividendo parseado no cliente (extrato da corretora).</summary>
public class BrokerDividendDto
{
    /// <summary>Símbolo do fornecedor (Yahoo), ex.: "VUAA.DE" — usado para associar à posição.</summary>
    public string ProviderSymbol { get; set; } = string.Empty;
    /// <summary>Data (yyyy-MM-dd).</summary>
    public string Date { get; set; } = string.Empty;
    public decimal AmountGross { get; set; }
    /// <summary>Retenção na fonte (positivo).</summary>
    public decimal WithholdingTax { get; set; }
    public string Currency { get; set; } = "EUR";
    /// <summary>Chave estável (ex.: "xtb:{id}") para deduplicação.</summary>
    public string ExternalId { get; set; } = string.Empty;
}
