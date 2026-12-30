namespace Finora.Application.DTOs.Admin;

/// <summary>Números do dashboard do backoffice. Só totais: nunca dados de uma pessoa nem valores financeiros dos utilizadores.</summary>
public record AdminStatsDto(
    AdminUserStats Users,
    IReadOnlyList<AdminMonthStats> Months,
    AdminPlanStats Plans,
    IReadOnlyList<AdminFunnelStats> Funnel,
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

/// <summary>
/// Percurso de quem se registou num período: quantos chegaram a cada etapa. Cada etapa conta-se por si
/// (não exige a anterior). Sem os parceiros convidados, que entram num agregado já montado.
/// </summary>
public class AdminFunnelStats
{
    /// <summary>Registados nos últimos N dias; 0 = desde sempre.</summary>
    public int Days { get; init; }
    public int Registered { get; init; }
    public int Confirmed { get; init; }
    public int WithAccount { get; init; }
    public int WithTransaction { get; init; }
    /// <summary>Já pagaram um plano, mesmo que o tenham cancelado depois.</summary>
    public int Paid { get; init; }
}

/// <summary>Saúde do sistema. <c>Level</c>: "ok", "warning" ou "error" (ver <c>SystemHealthRules</c>).</summary>
public record AdminHealthDto(AdminEmailHealth Emails, AdminQuoteHealth Quotes, AdminReportHealth Reports);

/// <summary>Envios dos últimos 7 dias. A última falha vem sempre sem o destinatário.</summary>
public record AdminEmailHealth(string Level, int Sent, int Failed, DateTime? LastSentAt, DateTime? LastFailedAt, string? LastFailedKind, string? LastError);

/// <param name="Updated">Símbolos com cotação recente, de <paramref name="Total"/> em carteira.</param>
public record AdminQuoteHealth(string Level, DateTime? LastUpdateAt, int Updated, int Total);

/// <param name="Missing">Relatórios de meses fechados que já deviam existir.</param>
public record AdminReportHealth(string Level, int Missing, DateTime? LastGeneratedAt);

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
