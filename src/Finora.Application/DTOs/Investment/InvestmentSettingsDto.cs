namespace Finora.Application.DTOs.Investment;

/// <summary>Definições de investimentos do agregado.</summary>
public class InvestmentSettingsDto
{
    /// <summary>Taxa de conversão de moeda da corretora (%), ex.: 0,5 para a XTB. 0 = sem taxa.</summary>
    public decimal BrokerFxFeePercent { get; set; }
}

/// <summary>Pedido para gravar as definições de investimentos (taxa entre 0 e 5%).</summary>
public class SaveInvestmentSettingsRequest
{
    public decimal BrokerFxFeePercent { get; set; }
}
