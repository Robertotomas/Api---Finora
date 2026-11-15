using Finora.Domain.Enums;

namespace Finora.Application.DTOs.Investment;

/// <summary>Uma transação parseada no cliente (a partir de Excel/CSV da corretora), pronta a importar.</summary>
public class BrokerTradeDto
{
    public string ProviderSymbol { get; set; } = string.Empty;
    public string BaseSymbol { get; set; } = string.Empty;
    /// <summary>ISIN do instrumento (se conhecido) — usado para resolver ticker/nome/cotação quando não há símbolo.</summary>
    public string? Isin { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Currency { get; set; } = "EUR";
    public string Exchange { get; set; } = string.Empty;
    public InstrumentType Type { get; set; }
    public InvestmentOperation Operation { get; set; }
    /// <summary>Data (yyyy-MM-dd).</summary>
    public string Date { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    /// <summary>Câmbio → EUR à data (derivado do montante do extrato). Null → o servidor calcula pela taxa histórica.</summary>
    public decimal? FxRateToEur { get; set; }
    /// <summary>Chave estável da transação (ex.: "xtb:{id}") para deduplicação.</summary>
    public string ExternalId { get; set; } = string.Empty;
}

/// <summary>Movimento de tesouraria parseado no cliente (depósito/levantamento).</summary>
public class BrokerDepositDto
{
    /// <summary>Data (yyyy-MM-dd).</summary>
    public string Date { get; set; } = string.Empty;
    /// <summary>Montante; positivo = depósito, negativo = levantamento.</summary>
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "EUR";
    /// <summary>Chave estável (ex.: "xtb:{id}") para deduplicação.</summary>
    public string ExternalId { get; set; } = string.Empty;
}

/// <summary>Outro movimento de caixa da corretora (juros, taxas, spinoffs) — só conta para os Fundos livres.</summary>
public class BrokerCashMovementDto
{
    /// <summary>Data (yyyy-MM-dd).</summary>
    public string Date { get; set; } = string.Empty;
    /// <summary>Montante com sinal (+ entrada, − saída).</summary>
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "EUR";
    /// <summary>"interest" | "fee" | "spinoff" | "other".</summary>
    public string Kind { get; set; } = "other";
    public string? Description { get; set; }
    /// <summary>Chave estável (ex.: "xtb:{id}") para deduplicação.</summary>
    public string ExternalId { get; set; } = string.Empty;
}

/// <summary>Pedido de importação (transações já parseadas no cliente).</summary>
public class BrokerImportRequest
{
    public List<BrokerTradeDto> Items { get; set; } = new();
    /// <summary>Depósitos/levantamentos do extrato (para a métrica "Depósitos").</summary>
    public List<BrokerDepositDto> Deposits { get; set; } = new();
    /// <summary>Dividendos do extrato (líquidos de retenção), para o retorno total.</summary>
    public List<BrokerDividendDto> Dividends { get; set; } = new();
    /// <summary>Outros movimentos de caixa (juros, taxas, spinoffs), para os Fundos livres.</summary>
    public List<BrokerCashMovementDto> CashMovements { get; set; } = new();
    /// <summary>true se o parser do cliente detetou linhas que não conseguiu interpretar.</summary>
    public bool HasUnparsedRows { get; set; }
    /// <summary>
    /// Amostras para inferir a taxa de conversão da corretora (só usadas no dry-run): operações em moeda
    /// estrangeira com o montante em € efetivamente debitado/creditado.
    /// </summary>
    public List<BrokerFxSampleDto> FxSamples { get; set; } = new();
}

/// <summary>Operação em moeda estrangeira com o montante em € efetivo (para inferir a taxa de conversão).</summary>
public class BrokerFxSampleDto
{
    public string Currency { get; set; } = string.Empty;
    /// <summary>Data (yyyy-MM-dd).</summary>
    public string Date { get; set; } = string.Empty;
    public InvestmentOperation Operation { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    /// <summary>Montante em € (sem sinal) pago na compra / recebido na venda.</summary>
    public decimal AmountEur { get; set; }
}

/// <summary>Taxa de conversão estimada a partir do extrato.</summary>
public class FxFeeEstimateDto
{
    /// <summary>Percentagem (ex.: 0,5), arredondada a 0,05 e limitada a 0–5.</summary>
    public decimal Percent { get; set; }
    /// <summary>"inferred" (montante em € vs. câmbio BCE).</summary>
    public string Source { get; set; } = "inferred";
    public int SampleSize { get; set; }
}

/// <summary>Resultado da importação de um extrato de corretora.</summary>
public class InvestmentImportResultDto
{
    /// <summary>true = apenas pré-visualização (nada foi gravado).</summary>
    public bool DryRun { get; set; }

    /// <summary>Total de transações detetadas no PDF.</summary>
    public int Detected { get; set; }

    /// <summary>Transações novas (criadas, ou que seriam criadas em dry-run).</summary>
    public int Created { get; set; }

    /// <summary>Duplicados ignorados (já existiam pelo mesmo ID de posição).</summary>
    public int Skipped { get; set; }

    /// <summary>true se o PDF tinha linhas que não foram interpretadas (layout inesperado).</summary>
    public bool HasUnparsedRows { get; set; }

    /// <summary>Mensagem de erro amigável quando a leitura falha (ex.: PDF não é da XTB).</summary>
    public string? Error { get; set; }

    /// <summary>Depósitos/levantamentos novos gravados (ou que o seriam em dry-run).</summary>
    public int DepositsImported { get; set; }

    /// <summary>Dividendos novos gravados (ou que o seriam em dry-run).</summary>
    public int DividendsImported { get; set; }

    /// <summary>Outros movimentos de caixa novos (juros, taxas, spinoffs) gravados (ou que o seriam em dry-run).</summary>
    public int CashMovementsImported { get; set; }

    /// <summary>Taxa de conversão inferida do extrato (só em dry-run; null sem amostras suficientes).</summary>
    public FxFeeEstimateDto? FxFeeEstimate { get; set; }

    public List<InvestmentImportItemDto> Items { get; set; } = new();
}

public class InvestmentImportItemDto
{
    public string ProviderSymbol { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Operation { get; set; } = string.Empty; // "Compra" | "Venda"
    public string Date { get; set; } = string.Empty;       // yyyy-MM-dd
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public string Currency { get; set; } = string.Empty;
    public string Status { get; set; } = "new";            // "new" | "duplicate"
}
