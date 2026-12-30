using Finora.Application.DTOs.Admin;
using Finora.Application.Interfaces;
using Finora.Application.Options;
using Finora.Domain.Enums;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Stripe;

namespace Finora.Infrastructure.Services;

public class AdminStatsService(
    ApplicationDbContext db,
    AdminAccess access,
    IOptions<AdminOptions> adminOptions,
    IOptions<StripeOptions> stripeOptions) : IAdminStatsService
{
    private const int MonthsShown = 12;
    private static readonly TimeSpan RevenueCacheTime = TimeSpan.FromMinutes(10);
    private static readonly SemaphoreSlim RevenueLock = new(1, 1);
    private static (DateTime At, AdminRevenueDto Data)? _revenue;

    public async Task<AdminStatsDto> GetAsync(CancellationToken ct = default)
    {
        // A conta de administração não é um utilizador da app: fica fora de todos os números.
        var admin = access.Email.ToLowerInvariant();

        // "Usou a app" = iniciou ou renovou a sessão (o token dura 60 min, por isso cada visita deixa registo).
        var users = await One<AdminUserStats>($"""
            select count(*)::int as "Total",
                   (count(*) filter (where exists (
                       select 1 from "RefreshTokens" t
                       where t."UserId" = u."Id" and t."CreatedAt" > now() - interval '30 days')))::int as "Active",
                   (count(*) filter (where not u."EmailConfirmed"))::int as "Unconfirmed",
                   (count(*) filter (where date_trunc('month', u."CreatedAt" at time zone 'Europe/Lisbon')
                       = date_trunc('month', now() at time zone 'Europe/Lisbon')))::int as "NewThisMonth"
            from "Users" u where lower(u."Email") <> {admin}
            """, ct);

        // Começa no 1.º mês com utilizadores (no máximo 12 meses), para o gráfico não abrir com meses vazios.
        var months = await Many<AdminMonthStats>($"""
            with bounds as (
                select date_trunc('month', now() at time zone 'Europe/Lisbon') as last,
                       (select date_trunc('month', min("CreatedAt") at time zone 'Europe/Lisbon')
                        from "Users" where lower("Email") <> {admin}) as first),
            months as (
                select generate_series(greatest(last - make_interval(months => {MonthsShown - 1}), coalesce(first, last)),
                                       last, interval '1 month') as month from bounds),
            created as (
                select date_trunc('month', "CreatedAt" at time zone 'Europe/Lisbon') as month, count(*) as n
                from "Users" where lower("Email") <> {admin} group by 1),
            active as (
                select date_trunc('month', t."CreatedAt" at time zone 'Europe/Lisbon') as month, count(distinct t."UserId") as n
                from "RefreshTokens" t join "Users" u on u."Id" = t."UserId"
                where lower(u."Email") <> {admin} and t."CreatedAt" > now() - interval '13 months' group by 1)
            select to_char(m.month, 'YYYY-MM') as "Month",
                   coalesce(c.n, 0)::int as "NewUsers",
                   (select coalesce(sum(n), 0) from created where month <= m.month)::int as "TotalUsers",
                   coalesce(a.n, 0)::int as "ActiveUsers"
            from months m left join created c on c.month = m.month left join active a on a.month = m.month
            order by m.month
            """, ct);

        // Mesma regra do GetActivePlanAsync: sem subscrição ativa = Free.
        var households = db.Households.Where(h => h.Users.Any(u => u.Email.ToLower() != admin));
        var householdCount = await households.CountAsync(ct);
        var paid = await db.Subscriptions
            .Where(s => s.Status == SubscriptionStatus.Active && s.Plan != SubscriptionPlan.Free && households.Any(h => h.Id == s.HouseholdId))
            .GroupBy(s => s.Plan)
            .Select(g => new { g.Key, Count = g.Select(s => s.HouseholdId).Distinct().Count() })
            .ToListAsync(ct);
        int Paid(SubscriptionPlan plan) => paid.FirstOrDefault(p => p.Key == plan)?.Count ?? 0;
        var (pro, couple) = (Paid(SubscriptionPlan.Pro), Paid(SubscriptionPlan.Couple));

        // Percurso desde o registo. Os convidados de um casal ficam de fora: entram num agregado já montado.
        var funnel = await Many<AdminFunnelStats>($"""
            with people as (
                select u."CreatedAt" as created, u."EmailConfirmed" as confirmed,
                       exists (select 1 from "Accounts" a where a."HouseholdId" = u."HouseholdId") as account,
                       exists (select 1 from "Transactions" t where t."HouseholdId" = u."HouseholdId")
                           or exists (select 1 from "RecurringTransactions" r where r."HouseholdId" = u."HouseholdId") as movement,
                       exists (select 1 from "Subscriptions" s where s."HouseholdId" = u."HouseholdId"
                           and s."Plan" <> {(int)SubscriptionPlan.Free} and s."StripeSubscriptionId" is not null) as paid
                from "Users" u where lower(u."Email") <> {admin} and not u."IsCoupleGuest")
            select p.days as "Days",
                   count(u.created)::int as "Registered",
                   (count(*) filter (where u.confirmed))::int as "Confirmed",
                   (count(*) filter (where u.account))::int as "WithAccount",
                   (count(*) filter (where u.movement))::int as "WithTransaction",
                   (count(*) filter (where u.paid))::int as "Paid"
            from (values (30), (90), (0)) p(days)
            left join people u on p.days = 0 or u.created > now() - make_interval(days => p.days)
            group by p.days
            """, ct);

        var openFeedback = await db.FeedbackTickets.CountAsync(t => t.Status != FeedbackStatus.Closed, ct);

        return new AdminStatsDto(users, months, new AdminPlanStats(Math.Max(0, householdCount - pro - couple), pro, couple),
            funnel, openFeedback, await GetDatabaseAsync(ct));
    }

    public async Task<AdminHealthDto> GetHealthAsync(CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;

        var emails = db.EmailDeliveries.AsNoTracking().Where(e => e.CreatedAt > now.AddDays(-7));
        var sent = await emails.CountAsync(e => e.Error == null, ct);
        var failed = await emails.CountAsync(e => e.Error != null, ct);
        var lastSent = await emails.Where(e => e.Error == null).MaxAsync(e => (DateTime?)e.CreatedAt, ct);
        var lastFailure = await emails.Where(e => e.Error != null).OrderByDescending(e => e.CreatedAt).FirstOrDefaultAsync(ct);

        var symbols = db.InvestmentHoldings.Where(h => h.ProviderSymbol != "").Select(h => h.ProviderSymbol).Distinct();
        var totalSymbols = await symbols.CountAsync(ct);
        var quoteDates = await db.InstrumentQuotes.Where(q => symbols.Contains(q.ProviderSymbol))
            .Select(q => q.UpdatedAt ?? q.CreatedAt).ToListAsync(ct);
        DateTime? lastQuote = quoteDates.Count == 0 ? null : quoteDates.Max();
        var updatedSymbols = quoteDates.Count(d => now - d <= SystemHealthRules.QuoteMaxAge);

        // Mesma regra do gerador: só agregados com plano pago ativo e com alguém lá dentro.
        var paying = (await db.Subscriptions.AsNoTracking()
                .Where(s => s.Status == SubscriptionStatus.Active && s.Household.Users.Any())
                .Select(s => new
                {
                    s.HouseholdId, s.Plan, s.StartedAt,
                    First = db.Subscriptions.Where(o => o.HouseholdId == s.HouseholdId && o.Plan != SubscriptionPlan.Free).Min(o => (DateTime?)o.StartedAt)
                }).ToListAsync(ct))
            .GroupBy(s => s.HouseholdId).Select(g => g.MaxBy(s => s.StartedAt)!)
            .Where(s => s.Plan != SubscriptionPlan.Free)
            .ToList();
        var payingIds = paying.Select(p => p.HouseholdId).ToList();
        var dataYears = (await db.Transactions.Where(t => payingIds.Contains(t.HouseholdId))
            .Select(t => new { t.HouseholdId, t.Date.Year }).Distinct().ToListAsync(ct)).Select(t => (t.HouseholdId, t.Year)).ToHashSet();
        var recurringSince = await db.RecurringTransactions.Where(r => payingIds.Contains(r.HouseholdId))
            .GroupBy(r => r.HouseholdId).Select(g => new { g.Key, Year = g.Min(r => r.StartYear) }).ToDictionaryAsync(g => g.Key, g => g.Year, ct);
        var plans = paying.Select(p =>
        {
            var first = p.First ?? p.StartedAt;
            var before = first.Year - 1;
            var hasData = dataYears.Contains((p.HouseholdId, before)) || recurringSince.TryGetValue(p.HouseholdId, out var since) && since <= before;
            return (p.HouseholdId, p.StartedAt, first, hasData);
        });
        var reports = await db.MonthlyReports.AsNoTracking().Select(r => new { r.HouseholdId, r.Year, r.Month }).ToListAsync(ct);
        var lastReport = await db.MonthlyReports.MaxAsync(r => (DateTime?)r.GeneratedAt, ct);
        var missing = SystemHealthRules.MissingReports(plans, reports.Select(r => (r.HouseholdId, r.Year, r.Month)).ToHashSet(),
            TimeZoneInfo.ConvertTimeFromUtc(now, TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon")));

        return new AdminHealthDto(
            new AdminEmailHealth(SystemHealthRules.Emails(lastSent, lastFailure?.CreatedAt, now), sent, failed,
                lastSent, lastFailure?.CreatedAt, lastFailure?.Kind, lastFailure?.Error),
            new AdminQuoteHealth(SystemHealthRules.Quotes(lastQuote, updatedSymbols, totalSymbols, now), lastQuote, updatedSymbols, totalSymbols),
            new AdminReportHealth(SystemHealthRules.Reports(missing), missing, lastReport));
    }

    private async Task<AdminDatabaseStats> GetDatabaseAsync(CancellationToken ct)
    {
        var size = await One<long>($"""select pg_database_size(current_database()) as "Value" """, ct);
        var connections = await One<int>($"""select count(*)::int as "Value" from pg_stat_activity where datname = current_database()""", ct);
        var maxConnections = await One<int>($"""select current_setting('max_connections')::int as "Value" """, ct);
        var tables = await Many<AdminTableSize>($"""
            select c.relname::text as "Name", pg_total_relation_size(c.oid) as "Bytes"
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname = 'public' and c.relkind = 'r' order by 2 desc limit 5
            """, ct);

        // Ficheiros (relatórios, capturas): o schema "storage" só existe no Supabase.
        long files = 0;
        if (await One<bool>($"""select to_regclass('storage.objects') is not null as "Value" """, ct))
            files = await One<long>($"""select coalesce(sum((metadata->>'size')::bigint), 0)::bigint as "Value" from storage.objects""", ct);

        const long mb = 1024 * 1024;
        return new AdminDatabaseStats(size, adminOptions.Value.DatabaseLimitMb * mb, files, adminOptions.Value.FilesLimitMb * mb,
            connections, maxConnections, tables);
    }

    public async Task<AdminRevenueDto?> GetRevenueAsync(CancellationToken ct = default)
    {
        var key = stripeOptions.Value.SecretKey;
        if (string.IsNullOrWhiteSpace(key)) return null;

        await RevenueLock.WaitAsync(ct);
        try
        {
            if (_revenue is { } cached && DateTime.UtcNow - cached.At < RevenueCacheTime) return cached.Data;

            var client = new StripeClient(key);
            long recurring = 0;
            var paying = 0;
            await foreach (var s in new Stripe.SubscriptionService(client)
                               .ListAutoPagingAsync(new SubscriptionListOptions { Limit = 100 }, cancellationToken: ct))
            {
                if (!StripeSubscriptionRules.IsLive(s.Status)) continue;
                paying++;
                if (s.CancelAtPeriodEnd || s.CancelAt != null) continue; // ainda paga, mas não vai renovar
                recurring += s.Items.Sum(i => StripeSubscriptionRules.MonthlyCents(
                    i.Price.UnitAmount ?? 0, i.Quantity, i.Price.Recurring?.Interval, i.Price.Recurring?.IntervalCount ?? 1));
            }

            var lisbon = TimeZoneInfo.FindSystemTimeZoneById("Europe/Lisbon");
            var now = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, lisbon);
            var first = new DateTime(now.Year, now.Month, 1).AddMonths(-(MonthsShown - 1));
            var months = Enumerable.Range(0, MonthsShown)
                .ToDictionary(i => first.AddMonths(i).ToString("yyyy-MM"), _ => (Gross: 0L, Refunded: 0L, Fee: 0L));

            var options = new BalanceTransactionListOptions
            {
                Limit = 100,
                Created = new DateRangeOptions { GreaterThanOrEqual = TimeZoneInfo.ConvertTimeToUtc(first, lisbon) }
            };
            await foreach (var t in new BalanceTransactionService(client).ListAutoPagingAsync(options, cancellationToken: ct))
            {
                var month = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(t.Created, DateTimeKind.Utc), lisbon).ToString("yyyy-MM");
                if (!months.TryGetValue(month, out var m)) continue;
                if (t.Type is "charge" or "payment") months[month] = (m.Gross + t.Amount, m.Refunded, m.Fee + t.Fee);
                else if (t.Type is "refund" or "payment_refund") months[month] = (m.Gross, m.Refunded - t.Amount, m.Fee + t.Fee);
            }

            var data = new AdminRevenueDto(
                key.Contains("_test_"), stripeOptions.Value.Currency.ToUpperInvariant(), recurring, paying,
                months.OrderBy(m => m.Key).Select(m => new AdminRevenueMonth(m.Key, m.Value.Gross, m.Value.Refunded, m.Value.Fee)).ToList());
            _revenue = (DateTime.UtcNow, data);
            return data;
        }
        finally
        {
            RevenueLock.Release();
        }
    }

    // SqlQuery passa os valores interpolados como parâmetros (não há concatenação de SQL).
    private Task<List<T>> Many<T>(FormattableString sql, CancellationToken ct) => db.Database.SqlQuery<T>(sql).ToListAsync(ct);
    private async Task<T> One<T>(FormattableString sql, CancellationToken ct) => (await Many<T>(sql, ct)).Single();
}
