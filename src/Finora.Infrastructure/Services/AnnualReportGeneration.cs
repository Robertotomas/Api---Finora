using System.Text;
using Finora.Application.DTOs.Reports;
using Finora.Application.DTOs.Dashboard;
using Finora.Domain.Entities;
using Finora.Domain.Enums;
using Microsoft.Extensions.Logging;
using static Finora.Domain.Localization.Texts;

namespace Finora.Infrastructure.Services;

// Relatório anual ("O seu ano"): um MonthlyReport com Month = 0. Mesmos cartões e estilos do mensal.
public partial class MonthlyReportGenerationService
{
    /// <summary>Versão do template anual (incrementar ao mudar o layout do <see cref="BuildAnnualHtml"/>).</summary>
    public const int AnnualTemplateVersion = 1;

    private const int TopExpensesShown = 5;

    private sealed record AnnualData(
        AnnualSummary Summary,
        IReadOnlyList<(string Name, string Category, DateTime Date, decimal Amount)> TopExpenses,
        IReadOnlyList<SavingsObjective> Objectives,
        IReadOnlyList<MemberRow>? Members,
        NetWorthReportSection? NetWorth,
        InvestmentsReportSection? Investments,
        decimal Realized,
        decimal Dividends);

    private async Task<string> BuildAnnualHtmlAsync(Guid householdId, Guid actingUserId, int year, CancellationToken ct)
    {
        var dashboard = await _dashboardService.GetDashboardAsync(householdId, actingUserId, year, month: 0, trendMonths: 120, ct);
        var summary = AnnualSummary.Build(dashboard.MonthlyTrend.Select(t => (t.Year, t.Month, t.Income, t.Expenses)), year);

        var start = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var transactions = await _transactionRepository.GetByHouseholdAsync(householdId, null, start, start.AddYears(1).AddTicks(-1), null, ct);
        var topExpenses = transactions
            .Where(t => t.Type == TransactionType.Expense)
            .OrderByDescending(t => t.Amount)
            .Select(t =>
            {
                var category = TransactionCategoryLabels.Labels.TryGetValue(t.Category, out var label) ? T(label) : T("Outro");
                var name = !string.IsNullOrWhiteSpace(t.Description) ? t.Description : !string.IsNullOrWhiteSpace(t.EntityName) ? t.EntityName : category;
                return (name, category, t.Date, t.Amount);
            })
            .DistinctBy(e => e.name.Trim().ToLowerInvariant()) // a renda de cada mês ocupava a lista toda
            .Take(TopExpensesShown)
            .ToList();

        var objectives = (await _objectiveRepository.GetByHouseholdAsync(householdId, ct))
            .Where(o => o.CompletedAt?.Year == year)
            .OrderBy(o => o.CompletedAt)
            .ToList();

        var members = await BuildMemberBreakdownAsync(householdId, year, 1, 12, ct);
        var (netWorth, investments, realized, dividends) = await BuildAnnualWealthAsync(householdId, actingUserId, year, dashboard, ct);

        return BuildAnnualHtml(dashboard, year, new AnnualData(summary, topExpenses, objectives, members, netWorth, investments, realized, dividends));
    }

    /// <summary>Património e carteira no início e no fim do ano. Como no mensal, uma falha aqui só tira estas secções.</summary>
    private async Task<(NetWorthReportSection? NetWorth, InvestmentsReportSection? Investments, decimal Realized, decimal Dividends)> BuildAnnualWealthAsync(
        Guid householdId, Guid actingUserId, int year, DashboardDto dashboard, CancellationToken ct)
    {
        try
        {
            var (start, end) = (new DateOnly(year - 1, 12, 31), new DateOnly(year, 12, 31));
            var period = await _investmentService.GetPeriodAsync(householdId, start, end, ct);
            var assets = await _assetRepository.GetByHouseholdIdAsync(householdId, ct);

            InvestmentsReportSection? investments = null;
            var held = period?.Holdings.Where(h => h.HeldInPeriod).ToList() ?? new();
            if (period != null && held.Count > 0)
            {
                var (abs, pct) = PortfolioPeriodMath.TotalReturn(period.StartValueEur, period.StartCostEur, period.EndValueEur, period.EndCostEur,
                    period.RealizedEur, period.RealizedCostEur, period.DividendsEur);
                var movers = held.Select(h =>
                {
                    var (change, changePct) = PortfolioPeriodMath.TotalReturn(h.StartValueEur, h.StartCostEur, h.EndValueEur, h.EndCostEur,
                        h.RealizedEur, h.RealizedCostEur, h.DividendsEur);
                    return new InvestmentMoverItem(string.IsNullOrWhiteSpace(h.Name) ? h.Symbol : h.Name, h.Symbol, Math.Round(change, 2), changePct);
                });
                var (gainers, losers) = PortfolioPeriodMath.TopMovers(movers, m => m.Change);
                investments = new InvestmentsReportSection(period.EndValueEur, period.EndCostEur, period.EndCashEur, abs, pct, period.NetDepositsEur, gainers, losers);
            }

            var accountsStart = (await _dashboardService.GetDashboardAsync(householdId, actingUserId, start.Year, start.Month, trendMonths: 1, ct))
                .AccountBalancesAtPeriod.Sum(a => a.Balance);
            var netWorth = new NetWorthReportSection(
                dashboard.AccountBalancesAtPeriod.Sum(a => a.Balance),
                period == null ? 0m : period.EndValueEur + period.EndCashEur,
                assets.Sum(a => a.ValueOn(end)),
                accountsStart + (period == null ? 0m : period.StartValueEur + period.StartCashEur) + assets.Sum(a => a.ValueOn(start)),
                []);
            return (netWorth, investments, period?.RealizedEur ?? 0m, period?.DividendsEur ?? 0m);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Annual report: net worth/investments failed for household {HouseholdId} {Year}; rendering without them", householdId, year);
            return (null, null, 0m, 0m);
        }
    }

    private static string BuildAnnualHtml(DashboardDto d, int year, AnnualData data)
    {
        var cur = d.Currency;
        var s = data.Summary;
        var expItems = CategoryItems(d.ExpensesByCategory.Select(x => (x.Category, x.CategoryName, x.Amount, x.Percentage)));
        var incItems = CategoryItems(d.IncomeByCategory.Select(x => (x.Category, x.CategoryName, x.Amount, x.Percentage)));
        var partial = s.Months.Count is > 0 and < 12;

        var sb = new StringBuilder();
        AppendDocumentHead(sb);

        sb.AppendLine("<header class=\"report-header\"><div>");
        sb.AppendLine($"<div class=\"brand\">{LogoSvg}<span>FinoraFlow</span></div>");
        sb.AppendLine($"<div class=\"micro\">{T("Relatório anual")}</div>");
        sb.AppendLine($"<h1>{T("O seu ano de {0}", year)}</h1>");
        var sub = partial
            ? T("Resumo das suas finanças, com dados desde {0}.", H(MonthLong(s.Months[0].Month)))
            : T("Resumo das suas finanças ao longo do ano.");
        sb.AppendLine($"<div class=\"header-sub\">{sub}</div>");
        sb.AppendLine("</div>");
        sb.AppendLine($"<div class=\"header-meta\">{T("Período")}<br/><span class=\"strong num\">01/01/{year} – 31/12/{year}</span></div>");
        sb.AppendLine("</header>");

        // ── KPIs ──
        var vsPrev = $"vs. {year - 1}";
        var noPrev = $"<span>{T("no ano")}</span>";
        sb.AppendLine("<div class=\"kpis\">");
        sb.AppendLine(Kpi(T("Receitas"), d.MonthlyIncome, cur, s.Previous is { Income: > 0 } p1 ? DeltaBadge(d.MonthlyIncome, p1.Income, higherIsGood: true, vsPrev) : noPrev));
        sb.AppendLine(Kpi(T("Despesas"), d.MonthlyExpenses, cur, s.Previous is { Expenses: > 0 } p2 ? DeltaBadge(d.MonthlyExpenses, p2.Expenses, higherIsGood: false, vsPrev) : noPrev));
        sb.AppendLine(Kpi(T("Poupança"), d.MonthlySavings, cur, d.MonthlyIncome > 0
            ? $"<span class=\"badge {(d.MonthlySavings >= 0 ? "badge--success" : "badge--danger")}\">{Pct(d.MonthlySavings / d.MonthlyIncome * 100m)}</span><span>{T("das receitas")}</span>"
            : $"<span>{T("Sem receitas no ano")}</span>"));
        sb.AppendLine(Kpi(T("Saldo total"), d.TotalBalance, cur, $"<span>{T("a 31 de dezembro")}</span>"));
        sb.AppendLine("</div>");

        // ── Mês a mês ──
        if (s.Months.Count > 0)
        {
            sb.AppendLine("<section class=\"card card-breakable\"><div class=\"keep-together\">");
            sb.AppendLine($"<div class=\"card-head\"><div><h2>{T("O ano mês a mês")}</h2><div class=\"card-sub\">{T("Receitas e despesas de cada mês.")}</div></div>");
            sb.AppendLine($"<div class=\"chart-legend\"><span class=\"item\"><span class=\"dot\" style=\"background:#15803d\"></span>{T("Receitas")}</span><span class=\"item\"><span class=\"dot\" style=\"background:#dc2626\"></span>{T("Despesas")}</span></div></div>");
            sb.Append("<div class=\"stats\">");
            sb.Append(Stat(T("Despesa média"), Money(s.AverageExpenses, cur), T("por mês")));
            if (s.Months.Count > 1)
            {
                sb.Append(Stat(T("Melhor mês"), Capital(MonthLong(s.Best!.Month)), T("{0} de saldo", Money(s.Best.Savings, cur))));
                sb.Append(Stat(T("Mês mais apertado"), Capital(MonthLong(s.Worst!.Month)), T("{0} de saldo", Money(s.Worst.Savings, cur))));
            }
            sb.Append(Stat(T("Meses a poupar"), T("{0} de {1}", s.PositiveMonths, s.Months.Count), T("com saldo positivo")));
            sb.AppendLine("</div>");
            if (s.Months.Count > 1)
                sb.AppendLine("<div class=\"chart-box\" style=\"margin-top:12px;height:150px\"><canvas id=\"cBar\"></canvas></div>");
            sb.AppendLine("</div>");

            sb.AppendLine($"<table style=\"margin-top:10px\"><thead><tr><th>{T("Mês")}</th><th class=\"r\">{T("Receitas")}</th><th class=\"r\">{T("Despesas")}</th><th class=\"r\">{T("Poupança")}</th></tr></thead><tbody>");
            foreach (var m in s.Months)
                sb.AppendLine(MonthRow(H(Capital(MonthLong(m.Month))), m.Income, m.Expenses));
            sb.AppendLine(MonthRow($"<span class=\"strong\">{T("Total")}</span>", d.MonthlyIncome, d.MonthlyExpenses));
            sb.AppendLine("</tbody></table></section>");
        }

        string MonthRow(string name, decimal income, decimal expenses) =>
            $"<tr><td class=\"row-tight\">{name}</td><td class=\"r num row-tight\">{Money(income, cur)}</td><td class=\"r num row-tight\">{Money(expenses, cur)}</td>" +
            $"<td class=\"r num strong row-tight{(income < expenses ? " neg" : "")}\">{Money(income - expenses, cur)}</td></tr>";

        // ── Património e investimentos ──
        if (data.NetWorth is { } nw && (nw.Total != 0m || nw.PreviousTotal != 0m))
            AppendNetWorthCard(sb, nw, cur, new DateOnly(year, 12, 31), T("Património no fim do ano"), T("desde o início do ano"));
        if (data.Investments is { } inv)
        {
            string? note = (data.Realized, data.Dividends) switch
            {
                (0m, 0m) => null,
                (_, 0m) => T("O resultado inclui {0} de vendas.", SignedMoney(data.Realized, cur)),
                (0m, _) => T("O resultado inclui {0} de dividendos.", SignedMoney(data.Dividends, cur)),
                _ => T("O resultado inclui {0} de vendas e {1} de dividendos.", SignedMoney(data.Realized, cur), SignedMoney(data.Dividends, cur)),
            };
            AppendInvestmentsCard(sb, inv, cur, new InvestmentCardTexts(
                T("Carteira no fim do ano, em euros."), T("Resultado do ano"), T("Depósitos no ano"),
                T("Sem subidas este ano."), T("Sem descidas este ano."), note));
        }

        // ── Para onde foi o dinheiro ──
        AppendCategoryCard(sb, T("Despesas por categoria"), T("Para onde foi o dinheiro este ano."), "cExp", expItems, cur, T("Sem despesas registadas neste ano."));
        if (data.TopExpenses.Count > 0)
        {
            sb.AppendLine("<section class=\"card\">");
            sb.AppendLine($"<div class=\"card-head\"><div><h2>{T("Maiores despesas")}</h2><div class=\"card-sub\">{T("Os movimentos mais altos do ano, sem repetidos nem recorrentes.")}</div></div></div>");
            sb.AppendLine($"<table><thead><tr><th>{T("Movimento")}</th><th>{T("Data")}</th><th class=\"r\">{T("Montante")}</th></tr></thead><tbody>");
            foreach (var e in data.TopExpenses)
            {
                var category = e.Name == e.Category ? "" : $"<span class=\"muted\"> · {H(e.Category)}</span>";
                sb.AppendLine($"<tr><td>{H(e.Name)}{category}</td><td class=\"num\">{e.Date:dd}/{e.Date:MM}</td><td class=\"r num strong\">{Money(e.Amount, cur)}</td></tr>");
            }
            sb.AppendLine("</tbody></table></section>");
        }
        AppendCategoryCard(sb, T("Receitas por categoria"), T("De onde veio o dinheiro este ano."), "cInc", incItems, cur, T("Sem receitas registadas neste ano."));

        if (data.Members is { Count: > 0 } members)
            AppendMembersCard(sb, members, cur);

        if (data.Objectives.Count > 0)
        {
            sb.AppendLine("<section class=\"card\">");
            sb.AppendLine($"<div class=\"card-head\"><div><h2>{T("Objetivos concluídos")}</h2><div class=\"card-sub\">{T("O que conseguiu alcançar este ano.")}</div></div></div>");
            sb.AppendLine($"<table><thead><tr><th>{T("Objetivo")}</th><th>{T("Concluído em")}</th><th class=\"r\">{T("Valor")}</th></tr></thead><tbody>");
            foreach (var o in data.Objectives)
                sb.AppendLine($"<tr><td>{H(o.Name)}</td><td>{H(Capital(MonthLong(o.CompletedAt!.Value.Month)))}</td><td class=\"r num strong\">{Money(o.TargetAmount, cur)}</td></tr>");
            sb.AppendLine("</tbody></table></section>");
        }

        sb.AppendLine($"<footer class=\"report-footer\"><span>{T("Gerado automaticamente pelo FinoraFlow")}</span><span>{T("Relatório anual de {0}", year)}</span></footer>");

        AppendChartData(sb, cur, incItems, expItems, xTicks: 12, s.Months
            .Select(m => new MonthlyTrendDto { Year = year, Month = m.Month, Label = Capital(MonthShort(m.Month).TrimEnd('.')), Income = m.Income, Expenses = m.Expenses })
            .ToList());
        return sb.ToString();
    }

    private static string Stat(string label, string value, string subHtml) =>
        $"<div class=\"stat\"><div class=\"micro\">{H(label)}</div><div class=\"stat-val num\">{H(value)}</div><div class=\"stat-sub\"><span>{subHtml}</span></div></div>";

    private static string MonthLong(int month) => Culture.DateTimeFormat.GetMonthName(month);
    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpper(s[0], Culture) + s[1..];
}
