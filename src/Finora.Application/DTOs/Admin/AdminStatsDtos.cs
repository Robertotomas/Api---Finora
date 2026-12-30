namespace Finora.Application.DTOs.Admin;

/// <summary>Números do dashboard do backoffice. Só totais: nunca dados de uma pessoa nem valores financeiros dos utilizadores.</summary>
public record AdminStatsDto(
    AdminUserStats Users,
    IReadOnlyList<AdminMonthStats> Months,
    AdminPlanStats Plans,
    int OpenFeedback,
    AdminDatabaseStats Database);

/// <param name="Active">Usaram a app nos últimos 30 dias.</param>
/// <param name="Unconfirmed">Registaram-se mas nunca confirmaram o email.</param>
public class AdminUserStats
{
    public int Total { get; init; }
    public int Active { get; init; }
    public int Unconfirmed { get; init; }
    public int NewThisMonth { get; init; }
}

public class AdminMonthStats
{
    /// <summary>yyyy-MM (hora de Lisboa).</summary>
    public string Month { get; init; } = string.Empty;
    public int NewUsers { get; init; }
    public int TotalUsers { get; init; }
    public int ActiveUsers { get; init; }
}

/// <summary>Agregados (casas) por plano ativo.</summary>
public record AdminPlanStats(int Free, int Pro, int Couple);

public record AdminDatabaseStats(
    long SizeBytes, long SizeLimitBytes, long FilesBytes, long FilesLimitBytes,
    int Connections, int MaxConnections, IReadOnlyList<AdminTableSize> Tables);

public class AdminTableSize
{
    public string Name { get; init; } = string.Empty;
    public long Bytes { get; init; }
}

/// <param name="TestMode">Chave de teste do Stripe: o dinheiro não é real.</param>
/// <param name="MonthlyRecurringCents">Valor mensal das subscrições ativas que vão renovar (as anuais contam 1/12).</param>
public record AdminRevenueDto(
    bool TestMode, string Currency, long MonthlyRecurringCents, int PayingCustomers, IReadOnlyList<AdminRevenueMonth> Months);

public record AdminRevenueMonth(string Month, long GrossCents, long RefundedCents, long FeeCents);
