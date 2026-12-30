namespace Finora.Application.DTOs.Investment;

/// <summary>
/// Carteira em dois momentos (ex.: fim do mês anterior e fim do mês), em EUR — usado pelo relatório mensal.
/// Valor/custo das posições à data (mesma reconstrução do gráfico de evolução) + dinheiro por investir.
/// </summary>
public class InvestmentPeriodDto
{
    public decimal StartValueEur { get; set; }
    public decimal StartCostEur { get; set; }
    public decimal StartCashEur { get; set; }
    public decimal EndValueEur { get; set; }
    public decimal EndCostEur { get; set; }
    public decimal EndCashEur { get; set; }

    /// <summary>Depósitos líquidos (depósitos − levantamentos) com data no período (início exclusivo, fim inclusivo).</summary>
    public decimal NetDepositsEur { get; set; }

    /// <summary>Ganhos realizados em vendas do período, e o custo do que foi vendido.</summary>
    public decimal RealizedEur { get; set; }
    public decimal RealizedCostEur { get; set; }
    /// <summary>Dividendos líquidos recebidos no período.</summary>
    public decimal DividendsEur { get; set; }

    public List<InvestmentPeriodHoldingDto> Holdings { get; set; } = new();
}

public class InvestmentPeriodHoldingDto
{
    public Guid HoldingId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Symbol { get; set; } = string.Empty;
    public decimal StartValueEur { get; set; }
    public decimal StartCostEur { get; set; }
    public decimal EndValueEur { get; set; }
    public decimal EndCostEur { get; set; }

    /// <summary>Detida em algum momento do período (aberta no início/fim ou com transações no período).</summary>
    public bool HeldInPeriod { get; set; }

    /// <summary>Ganhos realizados em vendas do período, e o custo do que foi vendido.</summary>
    public decimal RealizedEur { get; set; }
    public decimal RealizedCostEur { get; set; }
    /// <summary>Dividendos líquidos recebidos no período.</summary>
    public decimal DividendsEur { get; set; }
}
