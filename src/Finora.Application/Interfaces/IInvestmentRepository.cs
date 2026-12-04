using Finora.Domain.Entities;

namespace Finora.Application.Interfaces;

public interface IInvestmentRepository
{
    /// <summary>Inclui as transações.</summary>
    Task<InvestmentHolding?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Posição do agregado para um símbolo do fornecedor (inclui transações), ou null.</summary>
    Task<InvestmentHolding?> GetByProviderSymbolAsync(Guid householdId, string providerSymbol, CancellationToken cancellationToken = default);

    /// <summary>Inclui as transações de cada posição.</summary>
    Task<IReadOnlyList<InvestmentHolding>> GetByHouseholdIdAsync(Guid householdId, CancellationToken cancellationToken = default);

    Task<InvestmentHolding> CreateAsync(InvestmentHolding holding, CancellationToken cancellationToken = default);
    Task DeleteAsync(InvestmentHolding holding, CancellationToken cancellationToken = default);

    Task AddTransactionAsync(InvestmentTransaction transaction, CancellationToken cancellationToken = default);
    Task<InvestmentTransaction?> GetTransactionByIdAsync(Guid transactionId, CancellationToken cancellationToken = default);
    Task UpdateTransactionAsync(InvestmentTransaction transaction, CancellationToken cancellationToken = default);
    Task DeleteTransactionAsync(InvestmentTransaction transaction, CancellationToken cancellationToken = default);

    /// <summary>Todos os ProviderSymbol distintos em uso (para o job diário de preços).</summary>
    Task<IReadOnlyList<string>> GetDistinctProviderSymbolsAsync(CancellationToken cancellationToken = default);

    /// <summary>Posições (de todos os agregados) com estes símbolos, com tracking — para completar nome/logo no refresh.</summary>
    Task<IReadOnlyList<InvestmentHolding>> GetTrackedByProviderSymbolsAsync(IEnumerable<string> providerSymbols, CancellationToken cancellationToken = default);

    /// <summary>Grava as alterações às entidades com tracking.</summary>
    Task SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>Movimentos de tesouraria (depósitos/levantamentos) do agregado.</summary>
    Task<IReadOnlyList<InvestmentDeposit>> GetDepositsByHouseholdIdAsync(Guid householdId, CancellationToken cancellationToken = default);

    /// <summary>Grava vários depósitos de uma vez (import).</summary>
    Task AddDepositsAsync(IEnumerable<InvestmentDeposit> deposits, CancellationToken cancellationToken = default);
    /// <summary>Outros movimentos de caixa da corretora (juros, taxas, spinoffs). Lança se a tabela não existir.</summary>
    Task<IReadOnlyList<InvestmentCashMovement>> GetCashMovementsByHouseholdIdAsync(Guid householdId, CancellationToken cancellationToken = default);
    Task AddCashMovementsAsync(IEnumerable<InvestmentCashMovement> movements, CancellationToken cancellationToken = default);

    Task<InvestmentDeposit?> GetDepositByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task UpdateDepositAsync(InvestmentDeposit deposit, CancellationToken cancellationToken = default);
    Task DeleteDepositAsync(InvestmentDeposit deposit, CancellationToken cancellationToken = default);

    /// <summary>Dividendos do agregado (mais antigo primeiro).</summary>
    Task<IReadOnlyList<InvestmentDividend>> GetDividendsByHouseholdIdAsync(Guid householdId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<InvestmentDividend>> GetDividendsByHoldingIdAsync(Guid holdingId, CancellationToken cancellationToken = default);
    Task AddDividendsAsync(IEnumerable<InvestmentDividend> dividends, CancellationToken cancellationToken = default);
    Task<InvestmentDividend?> GetDividendByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task UpdateDividendAsync(InvestmentDividend dividend, CancellationToken cancellationToken = default);
    Task DeleteDividendAsync(InvestmentDividend dividend, CancellationToken cancellationToken = default);

    /// <summary>
    /// Taxa de conversão da corretora do agregado (%); 0 sem definição. Lança exceção de esquema
    /// (SchemaGuard) se a tabela HouseholdSettings ainda não existir.
    /// </summary>
    Task<decimal> GetBrokerFxFeePercentAsync(Guid householdId, CancellationToken cancellationToken = default);

    /// <summary>Grava a taxa de conversão da corretora do agregado (cria a linha de definições se faltar).</summary>
    Task SetBrokerFxFeePercentAsync(Guid householdId, decimal percent, CancellationToken cancellationToken = default);
}
