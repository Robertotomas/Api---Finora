using Finora.Application.Interfaces;
using Finora.Domain.Entities;
using Finora.Domain.Enums;

namespace Finora.Infrastructure.Services;

/// <summary>Estado de uma posição calculado a partir do ledger de transações (EUR + moeda do instrumento).</summary>
public sealed record PositionLedger
{
    /// <summary>Quantidade líquida (compras − vendas), ajustada a splits. Pode ser negativa se o ledger estiver incompleto.</summary>
    public decimal NetQuantity { get; init; }

    /// <summary>Custo médio ponderado por unidade (escala atual), na moeda do instrumento.</summary>
    public decimal AverageCostCcy { get; init; }

    /// <summary>Custo médio ponderado por unidade (escala atual), em EUR (inclui comissão e fee de câmbio).</summary>
    public decimal AverageCostEur { get; init; }

    /// <summary>Custo das unidades ainda detidas (EUR) = quantidade detida × custo médio.</summary>
    public decimal InvestedEur { get; init; }

    /// <summary>Ganho realizado (EUR) = Σ (receita líquida da venda − custo médio × unidades vendidas).</summary>
    public decimal RealizedGainEur { get; init; }

    /// <summary>Custo (EUR) das unidades vendidas — base para a % do ganho realizado.</summary>
    public decimal RealizedCostEur { get; init; }

    /// <summary>Total gasto em compras (EUR), base para a % do retorno total.</summary>
    public decimal TotalBuyCostEur { get; init; }

    /// <summary>true se houve pelo menos uma venda.</summary>
    public bool HasSales { get; init; }
}

/// <summary>
/// Contabilidade de uma posição pelo método do <b>custo médio ponderado</b> (o mesmo do gráfico de evolução):
/// cada compra recalcula o custo médio; cada venda realiza <c>receita líquida − custo médio × quantidade</c>
/// e não altera o custo médio. Quantidades ajustadas a splits (<see cref="SplitMath.AdjustQuantity"/>),
/// custos em EUR ao câmbio da transação (com a fee de câmbio). Lógica pura, testável.
/// </summary>
public static class PositionMath
{
    public static PositionLedger Compute(IEnumerable<InvestmentTransaction> transactions, IReadOnlyList<StockSplit>? splits = null)
    {
        splits ??= Array.Empty<StockSplit>();

        decimal netQty = 0m;   // soma com sinal (para apresentação, igual ao comportamento anterior)
        decimal held = 0m;     // quantidade detida (nunca < 0), base do custo médio
        decimal avgEur = 0m, avgCcy = 0m;
        decimal realized = 0m, realizedCost = 0m, totalBuy = 0m;
        var hasSales = false;

        foreach (var t in transactions.OrderBy(t => t.Date).ThenBy(t => t.CreatedAt))
        {
            var adjQty = SplitMath.AdjustQuantity(t.Quantity, splits, DateOnly.FromDateTime(t.Date));
            if (t.Operation == InvestmentOperation.Buy)
            {
                var costEur = BrokerCashMath.BuyCostEur(t);
                var costCcy = t.Quantity * t.UnitPrice + t.Commission;
                totalBuy += costEur;
                var newHeld = held + adjQty;
                if (newHeld > 0m)
                {
                    avgEur = (held * avgEur + costEur) / newHeld;
                    avgCcy = (held * avgCcy + costCcy) / newHeld;
                }
                held = newHeld;
                netQty += adjQty;
            }
            else
            {
                hasSales = true;
                netQty -= adjQty;
                if (adjQty <= 0m) continue;

                // Só se realiza contra unidades efetivamente detidas; vender mais do que o registado
                // (ledger incompleto) não gera ganho fantasma — a receita é proporcional ao que existia.
                var sold = Math.Min(adjQty, held);
                var proceeds = BrokerCashMath.SellProceedsEur(t) * (sold / adjQty);
                var cost = sold * avgEur;
                realized += proceeds - cost;
                realizedCost += cost;
                held -= sold;
            }
        }

        return new PositionLedger
        {
            NetQuantity = netQty,
            AverageCostCcy = avgCcy,
            AverageCostEur = avgEur,
            InvestedEur = held * avgEur,
            RealizedGainEur = realized,
            RealizedCostEur = realizedCost,
            TotalBuyCostEur = totalBuy,
            HasSales = hasSales,
        };
    }

    /// <summary>
    /// Fator a aplicar ao valor de mercado em EUR de uma posição em moeda estrangeira para refletir a
    /// <b>taxa de conversão da corretora</b> ao vender (ex.: XTB 0,5% → 0,995): o valor passa a ser o que
    /// receberia em euros, como a corretora mostra. Regra: EUR → 1; senão a taxa explícita da transação
    /// mais recente com taxa &gt; 0 (lançamentos manuais); senão a taxa por defeito do agregado
    /// (<paramref name="householdDefaultPercent"/> — as importações da XTB guardam taxa 0 porque o câmbio
    /// do extrato já inclui a taxa). Taxa limitada a 0..100.
    /// </summary>
    public static decimal SellFxFeeFactor(IEnumerable<InvestmentTransaction> transactions, string currency, decimal householdDefaultPercent)
    {
        if (string.Equals(currency, "EUR", StringComparison.OrdinalIgnoreCase)) return 1m;
        var latest = transactions
            .Where(t => t.FxFeePercent > 0m)
            .OrderByDescending(t => t.Date)
            .ThenByDescending(t => t.CreatedAt)
            .FirstOrDefault();
        var fee = Math.Clamp(latest?.FxFeePercent ?? householdDefaultPercent, 0m, 100m);
        return 1m - fee / 100m;
    }

    /// <summary>
    /// Variação do dia (EUR) de <paramref name="quantity"/> unidades: <c>qtd × (preço − fecho anterior) × câmbio</c>.
    /// Null sem fecho anterior válido ou sem quantidade.
    /// </summary>
    public static (decimal Eur, decimal Pct)? DayChange(decimal quantity, decimal price, decimal? previousClose, decimal fxToEur)
    {
        if (quantity <= 0m || previousClose is not > 0m) return null;
        var prev = previousClose.Value;
        return (quantity * (price - prev) * fxToEur, (price / prev - 1m) * 100m);
    }
}
