using Finora.Domain.Entities;
using Finora.Domain.Enums;

namespace Finora.Application.Interfaces;

public interface IRecurringTransactionRepository
{
    Task<RecurringTransaction?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<RecurringTransaction?> GetByIdTrackedAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Todas as versões (com tracking) de uma série: Id == seriesId ou SeriesId == seriesId.</summary>
    Task<IReadOnlyList<RecurringTransaction>> GetSeriesTrackedAsync(Guid householdId, Guid seriesId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<RecurringTransaction>> GetByHouseholdAsync(Guid householdId, CancellationToken cancellationToken = default);
    /// <summary>Text search over description/entity name (plus matching categories) for the household.</summary>
    Task<IReadOnlyList<RecurringTransaction>> SearchAsync(Guid householdId, string query, IReadOnlyCollection<TransactionCategory> categories, int limit, CancellationToken cancellationToken = default);
    /// <summary>Gets recurring transactions active in the given month.</summary>
    Task<IReadOnlyList<RecurringTransaction>> GetActiveForMonthAsync(Guid householdId, int year, int month, CancellationToken cancellationToken = default);
    /// <summary>Gets income and expenses totals from recurring for each month in the range.</summary>
    Task<IReadOnlyList<(int Year, int Month, decimal Income, decimal Expenses)>> GetAmountsByMonthAsync(Guid householdId, int startYear, int startMonth, int count, CancellationToken cancellationToken = default);
    Task<(int Year, int Month)?> GetMinimumStartMonthAsync(Guid householdId, CancellationToken cancellationToken = default);
    Task<(decimal TotalIncome, decimal TotalExpenses, IReadOnlyList<(int Category, decimal Amount)> IncomeByCategory, IReadOnlyList<(int Category, decimal Amount)> ExpensesByCategory)> GetAggregatedForMonthRangeAsync(
        Guid householdId, int startYear, int startMonth, int endYear, int endMonth, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<(int Category, decimal Amount)>> GetRecurringExpensesByCategoryAsync(Guid householdId, int year, int month, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<(int Category, decimal Amount)>> GetRecurringIncomeByCategoryAsync(Guid householdId, int year, int month, CancellationToken cancellationToken = default);
    Task<RecurringTransaction> CreateAsync(RecurringTransaction entity, CancellationToken cancellationToken = default);
    Task<RecurringTransaction> UpdateAsync(RecurringTransaction entity, CancellationToken cancellationToken = default);
    Task<int> CountByAccountIdAsync(Guid accountId, CancellationToken cancellationToken = default);
    Task ReassignAccountAsync(Guid fromAccountId, Guid toAccountId, CancellationToken cancellationToken = default);
}
