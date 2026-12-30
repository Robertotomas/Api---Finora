namespace Finora.Application.DTOs.Reports;

/// <summary>
/// Secções extra do relatório mensal (património, investimentos), já calculadas pelo serviço de geração —
/// o template só as desenha. Cada secção é null quando não se aplica.
/// </summary>
public sealed record MonthlyReportExtrasDto(NetWorthReportSection? NetWorth, InvestmentsReportSection? Investments);

/// <summary>Património no fim do mês (contas + investimentos com dinheiro por investir + bens e valores) e no fim do mês anterior.</summary>
public sealed record NetWorthReportSection(
    decimal Accounts,
    decimal Investments,
    decimal Assets,
    decimal PreviousTotal,
    IReadOnlyList<AssetRevaluationItem> Revaluations)
{
    public decimal Total => Accounts + Investments + Assets;
}

/// <summary>Avaliação de um bem registada no mês (exclui a avaliação base da aquisição).</summary>
public sealed record AssetRevaluationItem(string Name, decimal Value);

/// <summary>Resumo da carteira no período (mês ou ano). O resultado já inclui <c>Realized</c> (vendas) e <c>Dividends</c>.</summary>
public sealed record InvestmentsReportSection(
    decimal Value,
    decimal Cost,
    decimal UninvestedCash,
    decimal Change,
    decimal? ChangePct,
    decimal NetDeposits,
    IReadOnlyList<InvestmentMoverItem> Gainers,
    IReadOnlyList<InvestmentMoverItem> Losers,
    decimal Realized,
    decimal Dividends);

/// <summary>Posição com a variação do ganho no mês (€ e %).</summary>
public sealed record InvestmentMoverItem(string Name, string Symbol, decimal Change, decimal? ChangePct);
