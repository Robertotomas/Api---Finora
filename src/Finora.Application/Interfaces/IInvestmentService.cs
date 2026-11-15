using Finora.Application.DTOs.Investment;

namespace Finora.Application.Interfaces;

public interface IInvestmentService
{
    Task<IReadOnlyList<InvestmentHoldingDto>> GetByHouseholdAsync(Guid householdId, Guid userId, CancellationToken cancellationToken = default);
    Task<InvestmentHoldingDto?> GetByIdAsync(Guid id, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Adiciona uma transação (compra/venda); cria a posição se ainda não existir.</summary>
    Task<InvestmentHoldingDto?> AddTransactionAsync(AddTransactionRequest request, Guid householdId, Guid userId, CancellationToken cancellationToken = default);
    Task<InvestmentHoldingDto?> UpdateTransactionAsync(Guid transactionId, UpdateTransactionRequest request, Guid userId, CancellationToken cancellationToken = default);
    Task<InvestmentHoldingDto?> DeleteTransactionAsync(Guid transactionId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Elimina a posição inteira (e as suas transações).</summary>
    Task<bool> DeleteAsync(Guid id, Guid userId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<InstrumentSearchResultDto>> SearchAsync(string query, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<InvestmentHoldingDto>> RefreshHouseholdQuotesAsync(Guid householdId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Série de valor da carteira inteira (EUR) no intervalo. from/to nulos = desde a 1ª compra até hoje.</summary>
    Task<InvestmentHistoryDto> GetHouseholdHistoryAsync(Guid householdId, Guid userId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken = default);

    /// <summary>Série de valor de uma posição (EUR) no intervalo. from/to nulos = desde a 1ª compra até hoje.</summary>
    Task<InvestmentHistoryDto?> GetHoldingHistoryAsync(Guid holdingId, Guid userId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken = default);

    /// <summary>
    /// Carteira (EUR) no início e no fim do período (ex.: fim do mês anterior → fim do mês), por posição, com o dinheiro
    /// por investir e os depósitos do período. Uso interno (relatório mensal). null se não há investimentos até <paramref name="end"/>.
    /// </summary>
    Task<InvestmentPeriodDto?> GetPeriodAsync(Guid householdId, DateOnly start, DateOnly end, CancellationToken cancellationToken = default);

    /// <summary>Cotação histórica de um ticker (na moeda do instrumento), para o mini-gráfico de pré-visualização.</summary>
    Task<InstrumentPriceHistoryDto> GetInstrumentHistoryAsync(string providerSymbol, DateOnly from, DateOnly to, CancellationToken cancellationToken = default);

    /// <summary>Importa transações já parseadas no cliente (Excel/CSV). dryRun = só pré-visualização. Duplicados (mesmo ExternalId) são ignorados.</summary>
    Task<InvestmentImportResultDto> ImportTradesAsync(BrokerImportRequest request, Guid householdId, Guid userId, bool dryRun, CancellationToken cancellationToken = default);

    /// <summary>Total líquido depositado na corretora (em EUR), para a métrica "Depósitos".</summary>
    Task<InvestmentDepositsDto> GetDepositsSummaryAsync(Guid householdId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Adiciona um depósito à mão; se <c>AccountId</c> vier, debita essa conta. Devolve o total atualizado.</summary>
    Task<InvestmentDepositsDto> AddManualDepositAsync(AddDepositRequest request, Guid householdId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Edita um depósito; reconcilia o saldo da conta (reverte o antigo, aplica o novo).</summary>
    Task<InvestmentDepositsDto> UpdateDepositAsync(Guid depositId, UpdateDepositRequest request, Guid householdId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Elimina um depósito; se tinha debitado uma conta, devolve o montante ao saldo.</summary>
    Task<InvestmentDepositsDto> DeleteDepositAsync(Guid depositId, Guid householdId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Dividendos do agregado (totais em EUR + lista, mais recente primeiro).</summary>
    Task<InvestmentDividendsDto> GetDividendsAsync(Guid householdId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Adiciona um dividendo à mão. null se a posição não existir neste agregado.</summary>
    Task<InvestmentDividendsDto?> AddDividendAsync(SaveDividendRequest request, Guid householdId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Edita um dividendo. null se não existir (ou a posição não pertencer ao agregado).</summary>
    Task<InvestmentDividendsDto?> UpdateDividendAsync(Guid dividendId, SaveDividendRequest request, Guid householdId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Elimina um dividendo. null se não existir.</summary>
    Task<InvestmentDividendsDto?> DeleteDividendAsync(Guid dividendId, Guid householdId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Definições de investimentos do agregado (taxa de conversão da corretora). 0 se a migração ainda não estiver aplicada.</summary>
    Task<InvestmentSettingsDto> GetSettingsAsync(Guid householdId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Grava as definições (taxa 0–5%, senão ArgumentException). null se o utilizador não pertencer ao agregado. Lança exceção de esquema se a tabela ainda não existir.</summary>
    Task<InvestmentSettingsDto?> SaveSettingsAsync(SaveInvestmentSettingsRequest request, Guid householdId, Guid userId, CancellationToken cancellationToken = default);
}
