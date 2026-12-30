using Finora.Application.DTOs.Investment;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Finora.Application.DTOs.Dashboard;
using Finora.Application.DTOs.Reports;
using Finora.Application.Interfaces;
using Finora.Domain.Entities;
using Finora.Domain.Enums;
using Finora.Domain.Localization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using static Finora.Domain.Localization.Texts;

namespace Finora.Infrastructure.Services;

public partial class MonthlyReportGenerationService : IMonthlyReportGenerationService
{
    /// <summary>
    /// Current version of the HTML/PDF template. Bump this whenever <see cref="BuildHtmlDocument"/>
    /// changes layout — the background generator re-renders any stored report whose
    /// <see cref="MonthlyReport.TemplateVersion"/> is lower, so existing PDFs pick up the new layout.
    /// </summary>
    public const int CurrentTemplateVersion = 8; // v4: formato pt-PT explícito, "€", título+gráfico juntos; v5: milhares sempre separados; v6: redesenho com o sistema de design da app; v7: "fundos livres" (antes "por investir"); v8: resultado do mês com vendas e dividendos

    private readonly IDashboardService _dashboardService;
    private readonly IMonthlyReportRepository _monthlyReportRepository;
    private readonly IHouseholdRepository _householdRepository;
    private readonly IUserRepository _userRepository;
    private readonly ITransactionRepository _transactionRepository;
    private readonly IRecurringTransactionRepository _recurringRepository;
    private readonly ISubscriptionService _subscriptionService;
    private readonly IFileStorageService _fileStorage;
    private readonly IInvestmentService _investmentService;
    private readonly IAssetRepository _assetRepository;
    private readonly ISavingsObjectiveRepository _objectiveRepository;
    private readonly IConfiguration _configuration;
    private readonly ILogger<MonthlyReportGenerationService> _logger;

    private static readonly JsonSerializerOptions JsonHtmlSafe = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public MonthlyReportGenerationService(
        IDashboardService dashboardService,
        IMonthlyReportRepository monthlyReportRepository,
        IHouseholdRepository householdRepository,
        IUserRepository userRepository,
        ITransactionRepository transactionRepository,
        IRecurringTransactionRepository recurringRepository,
        ISubscriptionService subscriptionService,
        IFileStorageService fileStorage,
        IInvestmentService investmentService,
        IAssetRepository assetRepository,
        ISavingsObjectiveRepository objectiveRepository,
        IConfiguration configuration,
        ILogger<MonthlyReportGenerationService> logger)
    {
        _dashboardService = dashboardService;
        _monthlyReportRepository = monthlyReportRepository;
        _householdRepository = householdRepository;
        _userRepository = userRepository;
        _transactionRepository = transactionRepository;
        _recurringRepository = recurringRepository;
        _subscriptionService = subscriptionService;
        _fileStorage = fileStorage;
        _investmentService = investmentService;
        _assetRepository = assetRepository;
        _objectiveRepository = objectiveRepository;
        _configuration = configuration;
        _logger = logger;
    }

    /// <summary>URL do logo para o relatório: Logo.dev (se houver token) ou favicon do Google.</summary>
    private static string? AccountLogoUrl(string? domain, string? token)
    {
        if (string.IsNullOrWhiteSpace(domain)) return null;
        var enc = Uri.EscapeDataString(domain.Trim());
        return string.IsNullOrWhiteSpace(token)
            ? $"https://www.google.com/s2/favicons?domain={enc}&sz=64"
            : $"https://img.logo.dev/{enc}?token={token}&size=64&format=png";
    }

    public async Task GenerateDueReportsAsync(CancellationToken cancellationToken = default)
    {
        var householdIds = await _householdRepository.GetAllHouseholdIdsAsync(cancellationToken);
        _logger.LogInformation("Report generation: found {Count} households", householdIds.Count);

        foreach (var householdId in householdIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!await _subscriptionService.CanAccessMonthlyReportsAsync(householdId, cancellationToken))
            {
                _logger.LogInformation("Household {Id}: no report access, skipping", householdId);
                continue;
            }

            var users = await _userRepository.GetByHouseholdIdAsync(householdId, cancellationToken);
            if (users.Count == 0)
                continue;

            var anchorUser = users.OrderBy(u => u.CreatedAt).First();
            var tz = ResolveTimeZone(anchorUser.TimeZoneId);
            var localNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz);

            // Relatórios desde o mês em que o plano pago começou (inclusive) até ao último mês fechado.
            var planStart = await _subscriptionService.GetPaidPlanStartDateAsync(householdId, cancellationToken);
            var startDate = planStart ?? anchorUser.CreatedAt;

            _logger.LogInformation("Household {Id}: plan start {Year}-{Month:00}, checking up to {CurYear}-{CurMonth:00} (exclusive)",
                householdId, startDate.Year, startDate.Month, localNow.Year, localNow.Month);

            // O anual conta desde o 1.º plano pago: mudar de plano em janeiro não pode fazer perder o ano que acabou.
            var firstStart = await _subscriptionService.GetFirstPaidPlanStartDateAsync(householdId, cancellationToken) ?? startDate;
            var hasDataYearBefore = await HasDataInYearAsync(householdId, firstStart.Year - 1, cancellationToken);
            var due = ReportSchedule.DueMonths(startDate, localNow)
                .Concat(ReportSchedule.DueYears(firstStart, hasDataYearBefore, localNow).Select(y => (Year: y, Month: MonthlyReport.WholeYear)));

            foreach (var (reportYear, reportMonth) in due)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var existing = (await _monthlyReportRepository.ListByHouseholdAsync(householdId, reportYear, reportMonth, cancellationToken))
                    .FirstOrDefault();

                // Up-to-date report already exists → nothing to do.
                if (existing != null && existing.TemplateVersion >= TemplateVersionFor(reportMonth))
                {
                    _logger.LogInformation("Report {Year}-{Month:00} already up to date (v{Version}), skipping", reportYear, reportMonth, existing.TemplateVersion);
                    continue;
                }

                try
                {
                    if (existing != null)
                    {
                        // Stale layout → re-render in place with the current template.
                        _logger.LogInformation("Report {Year}-{Month:00} on old template (v{Old} < v{Cur}), re-rendering...", reportYear, reportMonth, existing.TemplateVersion, TemplateVersionFor(reportMonth));
                        await RegenerateReportAsync(existing.Id, householdId, anchorUser.Id, maxRenderWait: null, cancellationToken);
                        _logger.LogInformation("Re-rendered report for household {HouseholdId}: {Year}-{Month:00}", householdId, reportYear, reportMonth);
                    }
                    else
                    {
                        _logger.LogInformation("Generating report for {Year}-{Month:00}...", reportYear, reportMonth);
                        await GenerateForHouseholdMonthAsync(householdId, anchorUser.Id, reportYear, reportMonth, cancellationToken);
                        _logger.LogInformation("Generated report for household {HouseholdId}: {Year}-{Month:00}", householdId, reportYear, reportMonth);
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to generate report for household {HouseholdId}: {Year}-{Month:00}. Skipping to next.", householdId, reportYear, reportMonth);
                }
            }
        }
    }

    public async Task<Guid?> GenerateForHouseholdMonthAsync(
        Guid householdId,
        Guid actingUserId,
        int year,
        int month,
        CancellationToken cancellationToken = default)
    {
        if (year < 2000 || year > 2100 || month < MonthlyReport.WholeYear || month > 12)
            return null;
        using var _ = Use((await _userRepository.GetByIdAsync(actingUserId, cancellationToken))?.Language);

        if (!await _subscriptionService.CanAccessMonthlyReportsAsync(householdId, cancellationToken))
            return null;

        if (await _monthlyReportRepository.ExistsAsync(householdId, year, month, cancellationToken))
        {
            var existing = (await _monthlyReportRepository.ListByHouseholdAsync(householdId, year, month, cancellationToken))
                .FirstOrDefault();
            return existing?.Id;
        }

        var fileName = month == MonthlyReport.WholeYear ? $"{year}.pdf" : $"{year}-{month:00}.pdf";
        var relativePath = $"reports/{householdId:N}/{fileName}";

        var html = await BuildHtmlAsync(householdId, actingUserId, year, month, cancellationToken);
        var pdfBytes = await RenderGate.Shared.RunAsync(() => RenderPdfAsync(html, cancellationToken), maxWait: null, cancellationToken);

        await _fileStorage.UploadAsync(relativePath, pdfBytes, "application/pdf", cancellationToken);

        var entity = new MonthlyReport
        {
            Id = Guid.NewGuid(),
            HouseholdId = householdId,
            Year = year,
            Month = month,
            GeneratedAt = DateTime.UtcNow,
            FileRelativePath = relativePath,
            FileSizeBytes = pdfBytes.LongLength,
            TemplateVersion = TemplateVersionFor(month),
            CreatedAt = DateTime.UtcNow
        };

        try
        {
            await _monthlyReportRepository.AddAsync(entity, cancellationToken);
            return entity.Id;
        }
        catch (DbUpdateException)
        {
            var existing = (await _monthlyReportRepository.ListByHouseholdAsync(householdId, year, month, cancellationToken))
                .FirstOrDefault();
            return existing?.Id;
        }
    }

    public async Task<MonthlyReportListItemDto?> RegenerateReportAsync(
        Guid reportId,
        Guid householdId,
        Guid actingUserId,
        TimeSpan? maxRenderWait,
        CancellationToken cancellationToken = default)
    {
        var report = await _monthlyReportRepository.GetByIdAsync(reportId, cancellationToken);
        if (report == null || report.HouseholdId != householdId)
            return null;
        // O PDF sai no idioma de quem o pede; no gerador mensal, no do primeiro membro do agregado.
        using var _ = Use((await _userRepository.GetByIdAsync(actingUserId, cancellationToken))?.Language);

        if (!await _subscriptionService.CanAccessMonthlyReportsAsync(householdId, cancellationToken))
            return null;

        var html = await BuildHtmlAsync(householdId, actingUserId, report.Year, report.Month, cancellationToken);
        var pdfBytes = await RenderGate.Shared.RunAsync(() => RenderPdfAsync(html, cancellationToken), maxRenderWait, cancellationToken);
        await _fileStorage.UploadAsync(report.FileRelativePath, pdfBytes, "application/pdf", cancellationToken);

        var generatedAt = DateTime.UtcNow;
        var ok = await _monthlyReportRepository.UpdateGeneratedMetadataAsync(
            reportId,
            generatedAt,
            pdfBytes.LongLength,
            TemplateVersionFor(report.Month),
            cancellationToken);
        if (!ok)
            return null;

        return new MonthlyReportListItemDto
        {
            Id = reportId,
            Year = report.Year,
            Month = report.Month,
            GeneratedAt = generatedAt,
            FileSizeBytes = pdfBytes.LongLength
        };
    }

    /// <summary>Movimentos nesse ano, ou recorrentes que já tinham começado.</summary>
    private async Task<bool> HasDataInYearAsync(Guid householdId, int year, CancellationToken ct)
    {
        var start = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var any = await _transactionRepository.GetByHouseholdAsync(householdId, null, start, start.AddYears(1).AddTicks(-1), 1, ct);
        return any.Count > 0 || await _recurringRepository.GetMinimumStartMonthAsync(householdId, ct) is { } first && first.Year <= year;
    }

    private static int TemplateVersionFor(int month) => month == MonthlyReport.WholeYear ? AnnualTemplateVersion : CurrentTemplateVersion;

    private async Task<string> BuildHtmlAsync(Guid householdId, Guid actingUserId, int year, int month, CancellationToken ct)
    {
        if (month == MonthlyReport.WholeYear)
            return await BuildAnnualHtmlAsync(householdId, actingUserId, year, ct);

        var dashboard = CapDashboardToMonth(
            await _dashboardService.GetDashboardAsync(householdId, actingUserId, year, month, trendMonths: 120, ct), year, month);
        var memberBreakdown = await BuildMemberBreakdownAsync(householdId, year, month, month, ct);
        var extras = await BuildExtrasAsync(householdId, actingUserId, year, month, dashboard, ct);
        return BuildHtmlDocument(dashboard, year, month, memberBreakdown, extras, _configuration["LogoDev:Token"]);
    }

    /// <summary>
    /// Património e investimentos À DATA (fim do mês e fim do mês anterior), reutilizando a lógica existente:
    /// saldos das contas à data (DashboardRepository), carteira reconstruída com fechos/câmbio históricos +
    /// dinheiro por investir (InvestmentService.GetPeriodAsync) e bens pela avaliação mais recente ≤ data (Asset.ValueOn).
    /// Falhas aqui (ex.: dados de mercado indisponíveis) não impedem o relatório — as secções ficam de fora.
    /// </summary>
    private async Task<MonthlyReportExtrasDto?> BuildExtrasAsync(Guid householdId, Guid actingUserId, int year, int month, DashboardDto dashboard, CancellationToken ct)
    {
        try
        {
            var end = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
            var start = new DateOnly(year, month, 1).AddDays(-1); // último dia do mês anterior

            var period = await _investmentService.GetPeriodAsync(householdId, start, end, ct);
            var assets = await _assetRepository.GetByHouseholdIdAsync(householdId, ct);

            var inv = BuildInvestmentsSection(period);

            // ── Património (só se houver investimentos ou bens; senão é igual às contas, já mostradas) ──
            NetWorthReportSection? netWorth = null;
            var hasAssets = assets.Any(a => a.ValueOn(end) != 0m || a.ValueOn(start) != 0m);
            if (period != null || hasAssets)
            {
                var accountsEnd = dashboard.AccountBalancesAtPeriod.Sum(a => a.Balance);
                // Mesmo cálculo dos "Saldos por conta" (inclui o ajuste das recorrentes), mas para o mês anterior.
                var accountsStart = (await _dashboardService.GetDashboardAsync(householdId, actingUserId, start.Year, start.Month, trendMonths: 1, ct))
                    .AccountBalancesAtPeriod.Sum(a => a.Balance);
                var invEnd = period == null ? 0m : period.EndValueEur + period.EndCashEur;
                var invStart = period == null ? 0m : period.StartValueEur + period.StartCashEur;
                var assetsEnd = assets.Sum(a => a.ValueOn(end));
                var assetsStart = assets.Sum(a => a.ValueOn(start));

                var revaluations = new List<AssetRevaluationItem>();
                foreach (var a in assets.OrderBy(a => a.Name))
                {
                    var baseId = a.GetBaseValuation()?.Id;
                    var latestInMonth = a.Valuations
                        .Where(v => v.Id != baseId)
                        .Where(v => { var d = DateOnly.FromDateTime(v.Date); return d > start && d <= end; })
                        .OrderByDescending(v => v.Date).ThenByDescending(v => v.CreatedAt)
                        .FirstOrDefault();
                    if (latestInMonth != null)
                        revaluations.Add(new AssetRevaluationItem(a.Name, latestInMonth.Value));
                }

                netWorth = new NetWorthReportSection(accountsEnd, invEnd, assetsEnd,
                    accountsStart + invStart + assetsStart, revaluations);
            }

            return netWorth == null && inv == null ? null : new MonthlyReportExtrasDto(netWorth, inv);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Report extras (net worth/investments) failed for household {HouseholdId} {Year}-{Month:00}; rendering without them", householdId, year, month);
            return null;
        }
    }

    /// <summary>Resumo da carteira no período; null se não houve posições. O resultado inclui vendas e dividendos.</summary>
    private static InvestmentsReportSection? BuildInvestmentsSection(InvestmentPeriodDto? period)
    {
        var held = period?.Holdings.Where(h => h.HeldInPeriod).ToList();
        if (period == null || held is not { Count: > 0 }) return null;

        var (change, changePct) = PortfolioPeriodMath.TotalReturn(period.StartValueEur, period.StartCostEur, period.EndValueEur, period.EndCostEur,
            period.RealizedEur, period.RealizedCostEur, period.DividendsEur);
        var movers = held.Select(h =>
        {
            var (c, p) = PortfolioPeriodMath.TotalReturn(h.StartValueEur, h.StartCostEur, h.EndValueEur, h.EndCostEur,
                h.RealizedEur, h.RealizedCostEur, h.DividendsEur);
            return new InvestmentMoverItem(string.IsNullOrWhiteSpace(h.Name) ? h.Symbol : h.Name, h.Symbol, Math.Round(c, 2), p);
        });
        var (gainers, losers) = PortfolioPeriodMath.TopMovers(movers, m => m.Change);
        return new InvestmentsReportSection(period.EndValueEur, period.EndCostEur, period.EndCashEur, change, changePct,
            period.NetDepositsEur, gainers, losers, period.RealizedEur, period.DividendsEur);
    }

    private static TimeZoneInfo ResolveTimeZone(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId))
            return TimeZoneInfo.Utc;
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId.Trim());
        }
        catch
        {
            return TimeZoneInfo.Utc;
        }
    }

    private static async Task<byte[]> RenderPdfAsync(string html, CancellationToken cancellationToken)
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true
        });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(html, new PageSetContentOptions
        {
            WaitUntil = WaitUntilState.Load,
            Timeout = 120_000
        });
        // Allow CDN + Chart.js to load and paint
        await Task.Delay(2500, cancellationToken);
        var bytes = await page.PdfAsync(new PagePdfOptions
        {
            Format = "A4",
            PrintBackground = true,
            Margin = new Margin { Top = "12mm", Bottom = "12mm", Left = "12mm", Right = "12mm" }
        });
        return bytes;
    }

    /// <summary>
    /// Filters dashboard data so that only information up to the given month is included.
    /// Trend data after the report month is removed.
    /// </summary>
    private static DashboardDto CapDashboardToMonth(DashboardDto d, int year, int month)
    {
        var capYm = year * 12 + month;
        var filteredTrend = d.MonthlyTrend
            .Where(t => t.Year * 12 + t.Month <= capYm)
            .ToList();

        return d with { MonthlyTrend = filteredTrend };
    }

    private sealed record MemberRow(string Name, decimal Income, decimal Expenses)
    {
        public decimal Savings => Income - Expenses;
    }

    /// <summary>
    /// Repartição de receitas/despesas do período (meses de um ano) por membro responsável (movimentos via splits +
    /// recorrentes via ResponsibleUserId). O que não tem responsável (e transferências não contam)
    /// cai em "Sem responsável". Devolve null fora do Couple (menos de 2 membros).
    /// As somas reconciliam com os KPIs do agregado (mesmo conjunto de movimentos/recorrentes do mês).
    /// </summary>
    private async Task<IReadOnlyList<MemberRow>?> BuildMemberBreakdownAsync(Guid householdId, int year, int fromMonth, int toMonth, CancellationToken ct)
    {
        var members = await _userRepository.GetByHouseholdIdAsync(householdId, ct);
        if (members.Count < 2)
            return null;

        var memberIds = members.Select(m => m.Id).ToHashSet();
        var inc = new Dictionary<Guid, decimal>();
        var exp = new Dictionary<Guid, decimal>();

        void Add(TransactionType type, Guid? responsible, decimal amount)
        {
            var key = responsible.HasValue && memberIds.Contains(responsible.Value) ? responsible.Value : Guid.Empty;
            var dict = type == TransactionType.Income ? inc : exp;
            dict[key] = dict.GetValueOrDefault(key) + amount;
        }

        var start = new DateTime(year, fromMonth, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(year, toMonth, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1).AddTicks(-1);

        var txs = await _transactionRepository.GetByHouseholdAsync(householdId, null, start, end, null, ct);
        foreach (var t in txs)
        {
            if (t.Type == TransactionType.Transfer) continue;
            var responsible = t.Splits.Count == 0
                ? (Guid?)null
                : t.Splits.OrderByDescending(s => s.Percentage).First().UserId;
            Add(t.Type, responsible, t.Amount);
        }

        for (var month = fromMonth; month <= toMonth; month++)
        {
            foreach (var r in await _recurringRepository.GetActiveForMonthAsync(householdId, year, month, ct))
            {
                if (r.Type == TransactionType.Transfer) continue;
                var amount = r.AmountForMonth(month);
                if (amount == 0m) continue;
                Add(r.Type, r.ResponsibleUserId, amount);
            }
        }

        var rows = new List<MemberRow>();
        foreach (var m in members)
        {
            var name = $"{m.FirstName} {m.LastName}".Trim();
            if (string.IsNullOrEmpty(name)) name = m.Email;
            rows.Add(new MemberRow(name, inc.GetValueOrDefault(m.Id), exp.GetValueOrDefault(m.Id)));
        }

        var unInc = inc.GetValueOrDefault(Guid.Empty);
        var unExp = exp.GetValueOrDefault(Guid.Empty);
        if (unInc != 0m || unExp != 0m)
            rows.Add(new MemberRow(T("Sem responsável"), unInc, unExp));

        return rows;
    }

    // ── Template do relatório (v6): espelha o sistema de design da app (tokens.css / chartTheme.ts, tema claro) ──

    /// <summary>Paleta categórica clara — espelho de <c>CHART_SERIES_LIGHT</c> (chartTheme.ts).</summary>
    private static readonly string[] SeriesLight = { "#075e46", "#2563eb", "#d97706", "#7c3aed", "#db2777", "#0891b2", "#65a30d", "#64748b" };

    /// <summary>Cor por categoria — espelho de <c>CATEGORY_GROUP_COLORS</c>/<c>CATEGORY_GROUPS</c> (categoryMeta.ts).</summary>
    private static readonly IReadOnlyDictionary<TransactionCategory, string> CategoryColors = BuildCategoryColors();

    private static Dictionary<TransactionCategory, string> BuildCategoryColors()
    {
        var groups = new (string Color, TransactionCategory[] Categories)[]
        {
            ("#15803d", new[] { TransactionCategory.Salary, TransactionCategory.Investments, TransactionCategory.PurchaseRefunds, TransactionCategory.TaxRefund, TransactionCategory.BenefitsPensions, TransactionCategory.SelfEmployment, TransactionCategory.OtherIncome }),
            ("#f59e0b", new[] { TransactionCategory.Groceries, TransactionCategory.Restaurants, TransactionCategory.Cafes }),
            ("#3b82f6", new[] { TransactionCategory.Rent, TransactionCategory.HouseholdBills }),
            ("#6366f1", new[] { TransactionCategory.Fuel, TransactionCategory.PublicTransport, TransactionCategory.Parking, TransactionCategory.CarMaintenance, TransactionCategory.TaxiRideshare }),
            ("#8b5cf6", new[] { TransactionCategory.Pharmacy, TransactionCategory.Health, TransactionCategory.GymSports }),
            ("#ec4899", new[] { TransactionCategory.PersonalCare, TransactionCategory.Gifts, TransactionCategory.Leisure, TransactionCategory.Travel, TransactionCategory.Donations, TransactionCategory.Pets, TransactionCategory.Subscriptions }),
            ("#f97316", new[] { TransactionCategory.Shopping, TransactionCategory.Clothing, TransactionCategory.HomeFurniture, TransactionCategory.Electronics, TransactionCategory.CreditCard }),
            ("#0ea5e9", new[] { TransactionCategory.Education, TransactionCategory.Childcare }),
            ("#64748b", new[] { TransactionCategory.Taxes, TransactionCategory.FeesCommissions, TransactionCategory.ProfessionalServices, TransactionCategory.Insurance }),
            ("#94a3b8", new[] { TransactionCategory.OtherExpense }),
            ("#14b8a6", new[] { TransactionCategory.Transfer }),
        };
        var map = new Dictionary<TransactionCategory, string>();
        foreach (var (color, cats) in groups)
            foreach (var c in cats)
                map[c] = color;
        return map;
    }

    /// <summary>
    /// Cores das fatias do donut, como no <c>CategoryDoughnut.vue</c>: cor da categoria; se a cor já foi usada
    /// (mesmo grupo), a repetida usa a próxima cor livre da paleta categórica.
    /// </summary>
    private static List<string> DonutColors(IEnumerable<TransactionCategory> categories)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        var p = 0;
        foreach (var cat in categories)
        {
            var col = CategoryColors.TryGetValue(cat, out var c) ? c : "#94a3b8";
            if (used.Contains(col))
            {
                while (p < SeriesLight.Length * 2 && used.Contains(SeriesLight[p % SeriesLight.Length])) p++;
                col = SeriesLight[p % SeriesLight.Length];
                p++;
            }
            used.Add(col);
            result.Add(col);
        }
        return result;
    }

    private sealed record CatItem(string Name, decimal Amount, decimal Percentage, string Color);

    private static string H(string? s) => System.Net.WebUtility.HtmlEncode(s ?? string.Empty);

    private const string ReportCss = """
        *{box-sizing:border-box;}
        html,body{margin:0;padding:0;background:#ffffff;}
        /* Largura = área útil do A4 (210mm − 2×12mm): os gráficos medem-se à mesma largura no ecrã e na impressão (sem ficarem esticados). */
        body{width:186mm;}
        body{font-family:'Plus Jakarta Sans',system-ui,-apple-system,'Segoe UI',sans-serif;color:#1e293b;font-size:13px;line-height:1.45;-webkit-print-color-adjust:exact;print-color-adjust:exact;}
        .num{font-variant-numeric:tabular-nums;white-space:nowrap;}
        .micro{font-size:11px;font-weight:600;text-transform:uppercase;letter-spacing:.06em;color:#64748b;}
        .muted{color:#64748b;}
        .report-header{display:flex;justify-content:space-between;align-items:flex-end;gap:16px;padding-bottom:20px;margin-bottom:20px;border-bottom:1px solid #e8eaed;}
        .brand{display:flex;align-items:center;gap:8px;font-size:15px;font-weight:700;letter-spacing:-.01em;color:#0f172a;margin-bottom:18px;}
        .brand svg{width:26px;height:26px;display:block;}
        h1{margin:4px 0 2px;font-size:24px;font-weight:700;letter-spacing:-.02em;color:#0f172a;line-height:1.2;}
        .header-sub{font-size:13px;color:#64748b;}
        .header-meta{text-align:right;font-size:12px;color:#64748b;}
        .kpis{display:grid;grid-template-columns:repeat(4,minmax(0,1fr));gap:12px;margin-bottom:20px;}
        .kpi{border:1px solid #e8eaed;border-radius:16px;padding:16px;}
        .kpi-val{margin-top:6px;font-size:19px;font-weight:700;letter-spacing:-.02em;color:#0f172a;}
        .kpi-foot{margin-top:8px;min-height:20px;display:flex;align-items:center;gap:6px;font-size:12px;color:#64748b;}
        .badge{display:inline-flex;align-items:center;height:20px;padding:0 8px;border-radius:999px;font-size:11px;font-weight:600;white-space:nowrap;}
        .badge--success{background:#eaf4ee;color:#15803d;}
        .badge--danger{background:#fef2f2;color:#dc2626;}
        .badge--neutral{background:#f1f3f5;color:#475569;}
        .card{border:1px solid #e8eaed;border-radius:16px;padding:20px;margin-bottom:20px;}
        .card-head{display:flex;justify-content:space-between;align-items:flex-start;gap:16px;margin-bottom:16px;}
        .card h2{margin:0;font-size:16px;font-weight:600;letter-spacing:-.01em;color:#0f172a;line-height:1.3;}
        .card-sub{margin-top:2px;font-size:12px;color:#64748b;}
        .empty{font-size:13px;color:#64748b;padding:8px 0;}
        .dot{display:inline-block;width:8px;height:8px;border-radius:999px;flex-shrink:0;}
        .donut{display:flex;align-items:center;gap:28px;}
        .donut-chart{position:relative;flex:0 0 176px;width:176px;height:176px;}
        .donut-chart canvas{max-width:100%;max-height:100%;}
        .donut--stacked .donut-chart{margin:0 auto 16px;}
        .donut-center{position:absolute;inset:0;display:flex;flex-direction:column;align-items:center;justify-content:center;text-align:center;padding:0 26px;}
        .donut-center-value{font-size:15px;font-weight:700;letter-spacing:-.02em;color:#0f172a;}
        .legend{list-style:none;margin:0;padding:0;flex:1;min-width:0;}
        .legend li{display:grid;grid-template-columns:8px minmax(0,1fr) auto 46px;align-items:center;gap:8px;padding:6px 0;border-bottom:1px solid #f0f1f3;}
        .legend li:last-child{border-bottom:0;}
        .legend--cols{column-count:2;column-gap:28px;}
        .legend--cols li{break-inside:avoid;}
        .legend-name{overflow:hidden;text-overflow:ellipsis;white-space:nowrap;color:#1e293b;}
        .legend-val{font-weight:600;color:#0f172a;}
        .legend-pct{font-size:12px;color:#64748b;text-align:right;}
        table{width:100%;border-collapse:collapse;}
        th{padding:0 0 8px;text-align:left;font-size:11px;font-weight:600;text-transform:uppercase;letter-spacing:.06em;color:#64748b;border-bottom:1px solid #e8eaed;}
        td{padding:10px 0;font-size:13px;color:#1e293b;border-bottom:1px solid #f0f1f3;}
        tr:last-child td{border-bottom:0;}
        th+th,td+td{padding-left:12px;}
        .r{text-align:right;}
        td.row-tight{padding-top:3px;padding-bottom:3px;}
        .strong{font-weight:600;color:#0f172a;}
        .neg{color:#dc2626;}
        .name-cell{display:flex;align-items:center;gap:10px;}
        .acc-logo{width:24px;height:24px;border-radius:6px;border:1px solid #e8eaed;object-fit:contain;background:#ffffff;flex-shrink:0;}
        .acc-initial{display:inline-flex;align-items:center;justify-content:center;font-size:11px;font-weight:700;color:#64748b;}
        .split{margin-top:14px;padding-top:14px;border-top:1px solid #f0f1f3;}
        .split-bar{display:flex;gap:2px;height:8px;margin-top:8px;border-radius:999px;overflow:hidden;}
        .split-legend{display:flex;flex-wrap:wrap;gap:6px 18px;margin-top:10px;font-size:12px;color:#1e293b;}
        .split-legend .item{display:inline-flex;align-items:center;gap:6px;}
        .chart-legend{display:flex;gap:16px;font-size:12px;color:#64748b;white-space:nowrap;}
        .chart-legend .item{display:inline-flex;align-items:center;gap:6px;}
        .tile{border:1px solid #e8eaed;border-radius:12px;padding:14px 14px 10px;}
        .tile+.tile{margin-top:12px;}
        .tile-title{margin-bottom:8px;font-size:12px;font-weight:600;color:#475569;}
        .chart-box{position:relative;height:190px;}
        .chart-box canvas{max-width:100%;max-height:100%;}
        .sankey{position:relative;display:flex;align-items:stretch;}
        .sankey-col{position:relative;flex-shrink:0;}
        .sankey-col-left,.sankey-col-right{width:156px;}
        .sankey-col-center{display:flex;align-items:center;justify-content:center;width:96px;}
        .sankey-svg{flex:1;min-width:60px;}
        .sankey-node{position:absolute;left:0;right:0;display:flex;align-items:center;gap:8px;}
        .sankey-col-left .sankey-node{justify-content:flex-end;}
        .sankey-bar{flex-shrink:0;width:6px;height:100%;border-radius:3px;}
        .sankey-label{position:absolute;display:flex;flex-direction:column;justify-content:center;gap:1px;min-width:0;max-width:calc(100% - 14px);height:32px;overflow:hidden;transform:translateY(-50%);}
        .sankey-label-left{right:14px;align-items:flex-end;text-align:right;}
        .sankey-label-right{left:14px;align-items:flex-start;text-align:left;}
        .sankey-name{overflow:hidden;max-width:100%;font-size:12px;font-weight:600;line-height:1.25;color:#1e293b;white-space:nowrap;text-overflow:ellipsis;}
        .sankey-amount{font-size:11px;font-weight:500;font-variant-numeric:tabular-nums;line-height:1.25;color:#64748b;white-space:nowrap;}
        .sankey-center{position:absolute;left:0;right:0;display:flex;flex-direction:column;align-items:center;justify-content:center;}
        .sankey-center-bar{position:absolute;left:50%;width:6px;height:100%;border-radius:3px;background:#15803d;transform:translateX(-50%);}
        .sankey-center-label{position:relative;z-index:1;display:flex;flex-direction:column;align-items:center;padding:4px 8px;background:#ffffff;border:1px solid #e8eaed;border-radius:8px;}
        .sankey-center-amount{font-size:13px;font-weight:700;font-variant-numeric:tabular-nums;color:#0f172a;white-space:nowrap;}
        .sankey-center-sub{font-size:11px;color:#64748b;white-space:nowrap;}
        .pos{color:#15803d;}
        .nw-top{display:flex;align-items:center;gap:12px;flex-wrap:wrap;}
        .nw-total{font-size:26px;font-weight:700;letter-spacing:-.02em;color:#0f172a;line-height:1.2;}
        .nw-delta{display:flex;align-items:center;gap:6px;font-size:12px;color:#64748b;}
        .alloc-bar{display:flex;gap:2px;height:8px;margin:16px 0 14px;border-radius:999px;overflow:hidden;}
        .alloc{display:grid;grid-template-columns:repeat(3,minmax(0,1fr));gap:12px;}
        .alloc .micro{display:flex;align-items:center;gap:6px;}
        .alloc-val{margin-top:4px;font-size:15px;font-weight:600;color:#0f172a;}
        .alloc-pct{margin-left:6px;font-size:12px;font-weight:500;color:#64748b;}
        .notes{list-style:none;margin:14px 0 0;padding:12px 0 0;border-top:1px solid #f0f1f3;font-size:12px;color:#64748b;}
        .notes li+li{margin-top:4px;}
        .stats{display:grid;grid-template-columns:repeat(4,minmax(0,1fr));gap:12px;}
        .stat{border:1px solid #e8eaed;border-radius:12px;padding:12px 14px;}
        .stat-val{margin-top:4px;font-size:15px;font-weight:700;letter-spacing:-.01em;color:#0f172a;}
        .stat-sub{margin-top:4px;min-height:18px;display:flex;align-items:center;gap:6px;font-size:12px;color:#64748b;}
        .movers{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:24px;margin-top:18px;}
        .mover-list{list-style:none;margin:6px 0 0;padding:0;}
        .mover-list li{display:grid;grid-template-columns:minmax(0,1fr) auto 50px;align-items:center;gap:8px;padding:7px 0;border-bottom:1px solid #f0f1f3;}
        .mover-list li:last-child{border-bottom:0;}
        .mover-name{overflow:hidden;text-overflow:ellipsis;white-space:nowrap;color:#1e293b;}
        .mover-sym{margin-left:6px;font-size:11px;color:#94a3b8;}
        .mover-val{font-weight:600;}
        .mover-pct{font-size:12px;color:#64748b;text-align:right;}
        .report-footer{display:flex;justify-content:space-between;padding-top:12px;border-top:1px solid #e8eaed;font-size:11px;color:#94a3b8;}
        @media print{
          .card,.kpis{break-inside:avoid;}
          .card-breakable{break-inside:auto;}
          .keep-together,.legend li,tr{break-inside:avoid;}
          .card-head{break-after:avoid;}
        }
        """;

    // Gráficos: Chart.js (donuts, linha, barras) + Sankey em SVG/HTML — mesmas regras do chartTheme.ts (tema claro).
    private const string ReportJs = """
        const C={income:'#15803d',expense:'#dc2626',grid:'#f0f1f3',axis:'#94a3b8',text:'#1e293b',muted:'#64748b',strong:'#0f172a',surface:'#ffffff'};
        const SERIES=['#075e46','#2563eb','#d97706','#7c3aed','#db2777','#0891b2','#65a30d','#64748b'];
        const FONT={family:"'Plus Jakarta Sans', system-ui, sans-serif",size:11};
        function alpha(hex,a){const h=hex.replace('#','');return 'rgba('+parseInt(h.slice(0,2),16)+','+parseInt(h.slice(2,4),16)+','+parseInt(h.slice(4,6),16)+','+a+')';}
        function esc(s){return String(s).replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));}
        function fmt(v){const n=v.toLocaleString(D.locale,{useGrouping:'always',minimumFractionDigits:2,maximumFractionDigits:2});if(D.currency!=='EUR')return n+' '+D.currency;return D.locale==='pt-PT'?n+' €':(v<0?'-€'+n.slice(1):'€'+n);}
        function compact(v){if(!isFinite(v))return '';const a=Math.abs(v);try{return new Intl.NumberFormat(D.locale,{style:'currency',currency:D.currency||'EUR',notation:'compact',maximumFractionDigits:a>=1000&&a<10000?1:0}).format(v);}catch(e){return String(v);}}
        // Mais de 12 meses: anos anteriores agregados num só ponto, meses do último ano individuais.
        function aggregateTrend(t){
          if(t.labels.length<=12)return t;
          const last=t.years[t.years.length-1];const yrs=[...new Set(t.years.filter(y=>y<last))];
          const o={labels:[],income:[],expenses:[]};
          yrs.forEach(y=>{let si=0,se=0;t.years.forEach((yy,i)=>{if(yy===y){si+=t.income[i];se+=t.expenses[i];}});o.labels.push(String(y));o.income.push(si);o.expenses.push(se);});
          t.years.forEach((yy,i)=>{if(yy===last){o.labels.push(t.labels[i]);o.income.push(t.income[i]);o.expenses.push(t.expenses[i]);}});
          return o;}
        function scales(){return{
          x:{grid:{display:false},border:{display:false},ticks:{color:C.axis,font:FONT,padding:8,maxRotation:0,autoSkip:true,maxTicksLimit:D.xTicks}},
          y:{beginAtZero:true,grid:{color:C.grid,drawTicks:false},border:{display:false,dash:[3,3]},ticks:{color:C.axis,font:FONT,padding:8,maxTicksLimit:5,callback:v=>compact(Number(v))}}};}
        const BASE={responsive:true,maintainAspectRatio:false,animation:false,devicePixelRatio:2,events:[]};
        function donut(id,s){const el=document.getElementById(id);if(!el||!s.data.length)return;
          new Chart(el,{type:'doughnut',data:{labels:s.labels,datasets:[{data:s.data,backgroundColor:s.colors,borderColor:C.surface,borderWidth:2,borderRadius:4}]},
            options:{...BASE,cutout:'72%',layout:{padding:4},plugins:{legend:{display:false},tooltip:{enabled:false}}}});}
        function area(hex){return ctx=>{const a=ctx.chart.chartArea;if(!a)return alpha(hex,.04);const g=ctx.chart.ctx.createLinearGradient(0,a.top,0,a.bottom);g.addColorStop(0,alpha(hex,.08));g.addColorStop(1,alpha(hex,0));return g;};}
        function line(color,label,data){return{label,data,borderColor:color,borderWidth:2,backgroundColor:area(color),fill:true,tension:.3,pointRadius:0,borderCapStyle:'round',borderJoinStyle:'round'};}
        function bar(color,label,data){return{label,data,backgroundColor:color,borderRadius:6,borderSkipped:false,maxBarThickness:28,categoryPercentage:.7,barPercentage:.88};}
        function trendCharts(){const t=aggregateTrend(D.trend);
          const l=document.getElementById('cTrend');
          if(l)new Chart(l,{type:'line',data:{labels:t.labels,datasets:[line(C.income,D.t.income,t.income),line(C.expense,D.t.expenses,t.expenses)]},options:{...BASE,plugins:{legend:{display:false},tooltip:{enabled:false}},scales:scales()}});
          const b=document.getElementById('cBar');
          if(b)new Chart(b,{type:'bar',data:{labels:t.labels,datasets:[bar(C.income,D.t.income,t.income),bar(C.expense,D.t.expenses,t.expenses)]},options:{...BASE,plugins:{legend:{display:false},tooltip:{enabled:false}},scales:scales()}});}
        // Sankey — porta do TransactionsView.vue (receitas na cor de receita; despesas com a paleta sem o verde da marca).
        function buildSankey(){
          const c=document.getElementById('sankey');if(!c)return;
          const inc=D.inc,exp=D.exp;
          const totalInc=inc.data.reduce((a,b)=>a+b,0),totalExp=exp.data.reduce((a,b)=>a+b,0);
          if(totalInc===0&&totalExp===0)return;
          const gap=18,minH=4,W=200,LABEL_H=32;
          const H=Math.max(280,Math.max(inc.labels.length,exp.labels.length,1)*40+40);
          c.style.height=H+'px';
          const expPalette=SERIES.slice(1);
          function layoutLabels(nodes){const half=LABEL_H/2;let prev=-Infinity;
            nodes.forEach(n=>{const v=Math.max(n.y+n.h/2,prev+LABEL_H,half);n.ly=v;prev=v;});
            let next=Infinity;for(let i=nodes.length-1;i>=0;i--){const v=Math.min(nodes[i].ly,next-LABEL_H,H-half);nodes[i].ly=v;next=v;}}
          function nodes(kind,s,scaleTotal){if(!s.labels.length)return[];const n=s.labels.length;
            const itemsTotal=s.data.reduce((a,b)=>a+b,0);const ratio=scaleTotal>0?itemsTotal/scaleTotal:1;
            const extra=Math.max(0,(H-(n-1)*gap)*ratio-n*minH);
            const out=s.labels.map((name,i)=>({name,amount:s.data[i],color:kind==='income'?C.income:expPalette[i%expPalette.length],h:minH+(itemsTotal>0?(s.data[i]/itemsTotal)*extra:0),y:0,ly:0}));
            let yy=0;out.forEach(nd=>{nd.y=yy;yy+=nd.h+gap;});const off=(H-(yy-gap))/2;out.forEach(nd=>{nd.y+=off;});
            layoutLabels(out);return out;}
          const iN=nodes('income',inc,totalInc),eN=nodes('expense',exp,totalExp);
          const centerH=iN.length?Math.max(40,iN.reduce((s,n)=>s+n.h,0)):40;const centerTop=(H-centerH)/2;
          function path(sy,sH,dy,dH){const cx=W*.5;return 'M0,'+sy+' C'+cx+','+sy+' '+cx+','+dy+' '+W+','+dy+' L'+W+','+(dy+dH)+' C'+cx+','+(dy+dH)+' '+cx+','+(sy+sH)+' 0,'+(sy+sH)+' Z';}
          const iTot=iN.reduce((s,n)=>s+n.h,0);let dY=centerTop;
          const iL=iN.map(n=>{const dH=(n.h/iTot)*centerH;const p=path(n.y,n.h,dY,dH);dY+=dH;return{p,color:n.color};});
          const eCH=centerH*Math.min(1,totalInc>0?totalExp/totalInc:1);const eTot=eN.reduce((s,n)=>s+n.h,0);let sY=centerTop;
          const eL=eN.map(n=>{const sH=eTot>0?(n.h/eTot)*eCH:eCH/eN.length;const p=path(sY,sH,n.y,n.h);sY+=sH;return{p,color:n.color};});
          const label=(n,side)=>'<span class="sankey-label sankey-label-'+side+'" style="top:'+(n.ly-n.y)+'px"><span class="sankey-name">'+esc(n.name)+'</span><span class="sankey-amount">'+fmt(n.amount)+'</span></span>';
          const svg=links=>'<svg class="sankey-svg" viewBox="0 0 '+W+' '+H+'" preserveAspectRatio="none" style="height:'+H+'px">'+links.map(l=>'<path d="'+l.p+'" fill="'+l.color+'" fill-opacity="0.12"/>').join('')+'</svg>';
          let h='<div class="sankey-col sankey-col-left" style="height:'+H+'px">';
          iN.forEach(n=>{h+='<div class="sankey-node" style="top:'+n.y+'px;height:'+n.h+'px">'+label(n,'left')+'<div class="sankey-bar" style="background:'+n.color+'"></div></div>';});
          h+='</div>'+svg(iL);
          h+='<div class="sankey-col sankey-col-center" style="height:'+H+'px"><div class="sankey-center" style="top:'+centerTop+'px;height:'+centerH+'px"><div class="sankey-center-bar"></div><span class="sankey-center-label"><span class="sankey-center-amount">'+fmt(totalInc)+'</span><span class="sankey-center-sub">'+esc(D.t.totalIncome)+'</span></span></div></div>';
          h+=svg(eL)+'<div class="sankey-col sankey-col-right" style="height:'+H+'px">';
          eN.forEach(n=>{h+='<div class="sankey-node" style="top:'+n.y+'px;height:'+n.h+'px"><div class="sankey-bar" style="background:'+n.color+'"></div>'+label(n,'right')+'</div>';});
          h+='</div>';c.innerHTML=h;}
        function init(){
          if(window.Chart){Chart.defaults.font=FONT;Chart.defaults.color=C.axis;donut('cInc',D.inc);donut('cExp',D.exp);trendCharts();}
          buildSankey();}
        // Espera pela Plus Jakarta Sans (o canvas não re-renderiza quando a fonte chega), com limite de tempo.
        const fontsReady=document.fonts&&document.fonts.load?Promise.all(['400','600','700'].map(w=>document.fonts.load(w+" 12px 'Plus Jakarta Sans'"))):Promise.resolve();
        Promise.race([fontsReady,new Promise(r=>setTimeout(r,1500))]).catch(()=>{}).then(init);
        """;

    private const string LogoSvg = "<svg viewBox=\"0 0 32 32\" xmlns=\"http://www.w3.org/2000/svg\"><rect width=\"32\" height=\"32\" rx=\"7\" fill=\"#075E46\"/><g fill=\"#fff\" transform=\"translate(9.04 7.68) scale(0.756)\"><polygon points=\"0 0 20 0 16.25 5 0 5\"/><polygon points=\"7.5 7.5 16.5 7.5 12.75 12.5 7.5 12.5\"/><polygon points=\"0 7.5 5 7.5 5 17 0 22\"/></g></svg>";

    private static string BuildHtmlDocument(DashboardDto d, int year, int month, IReadOnlyList<MemberRow>? memberBreakdown, MonthlyReportExtrasDto? extras, string? logoDevToken)
    {
        var culture = Culture;
        var monthName = culture.DateTimeFormat.GetMonthName(month);
        var monthTitle = char.ToUpper(monthName[0], culture) + monthName.Substring(1);
        var cur = d.Currency;

        var expItems = CategoryItems(d.ExpensesByCategory.Select(x => (x.Category, x.CategoryName, x.Amount, x.Percentage)));
        var incItems = CategoryItems(d.IncomeByCategory.Select(x => (x.Category, x.CategoryName, x.Amount, x.Percentage)));

        var sb = new StringBuilder();
        AppendDocumentHead(sb);

        // ── Cabeçalho ──
        sb.AppendLine("<header class=\"report-header\"><div>");
        sb.AppendLine($"<div class=\"brand\">{LogoSvg}<span>FinoraFlow</span></div>");
        sb.AppendLine($"<div class=\"micro\">{T("Relatório mensal")}</div>");
        sb.AppendLine($"<h1>{H(monthTitle)} {year}</h1>");
        sb.AppendLine($"<div class=\"header-sub\">{T("Resumo das suas finanças em {0} de {1}.", H(monthName), year)}</div>");
        sb.AppendLine("</div>");
        sb.AppendLine($"<div class=\"header-meta\">{T("Período")}<br/><span class=\"strong num\">01/{month:00}/{year} – {DateTime.DaysInMonth(year, month):00}/{month:00}/{year}</span></div>");
        sb.AppendLine("</header>");

        // ── KPIs (valores neutros; verde/vermelho só nas variações) ──
        var prevYm = new DateTime(year, month, 1).AddMonths(-1);
        var prev = d.MonthlyTrend.FirstOrDefault(t => t.Year == prevYm.Year && t.Month == prevYm.Month);
        sb.AppendLine("<div class=\"kpis\">");
        var vsPrev = $"vs. {MonthShort(prevYm.Month)}";
        sb.AppendLine(Kpi(T("Receitas"), d.MonthlyIncome, cur, DeltaBadge(d.MonthlyIncome, prev?.Income, higherIsGood: true, vsPrev)));
        sb.AppendLine(Kpi(T("Despesas"), d.MonthlyExpenses, cur, DeltaBadge(d.MonthlyExpenses, prev?.Expenses, higherIsGood: false, vsPrev)));
        string savingsFoot;
        if (d.MonthlyIncome > 0)
        {
            var rate = d.MonthlySavings / d.MonthlyIncome * 100m;
            savingsFoot = $"<span class=\"badge {(rate >= 0 ? "badge--success" : "badge--danger")}\">{Pct(rate)}</span><span>{T("das receitas")}</span>";
        }
        else savingsFoot = $"<span>{T("Sem receitas no mês")}</span>";
        sb.AppendLine(Kpi(T("Poupança"), d.MonthlySavings, cur, savingsFoot));
        var nAcc = d.AccountBalancesAtPeriod.Count;
        sb.AppendLine(Kpi(T("Saldo total"), d.TotalBalance, cur, nAcc > 0 ? $"<span>{nAcc} {(nAcc == 1 ? T("conta") : T("contas"))}</span>" : ""));
        sb.AppendLine("</div>");

        // ── Património no fim do mês (contas + investimentos + bens e valores) ──
        if (extras?.NetWorth is { } nw)
            AppendNetWorthCard(sb, nw, cur, new DateOnly(year, month, DateTime.DaysInMonth(year, month)), T("Património no fim do mês"), vsPrev);

        // ── Investimentos (resumo do mês) ──
        if (extras?.Investments is { } inv)
            AppendInvestmentsCard(sb, inv, cur, new InvestmentCardTexts(
                T("Carteira no fim do mês, em euros."), T("Resultado do mês"), T("Depósitos no mês"),
                T("Sem subidas este mês."), T("Sem descidas este mês.")));

        // ── Por membro (apenas Couple) ──
        if (memberBreakdown is { Count: > 0 })
            AppendMembersCard(sb, memberBreakdown, cur);

        // ── Receitas / Despesas por categoria (donut + legenda HTML) ──
        AppendCategoryCard(sb, T("Receitas por categoria"), T("De onde veio o dinheiro este mês."), "cInc", incItems, cur, T("Sem receitas registadas neste mês."));
        AppendCategoryCard(sb, T("Despesas por categoria"), T("Para onde foi o dinheiro este mês."), "cExp", expItems, cur, T("Sem despesas registadas neste mês."));

        // ── Fluxo (Sankey) ──
        if (incItems.Count > 0 || expItems.Count > 0)
        {
            sb.AppendLine("<section class=\"card\">");
            sb.AppendLine($"<div class=\"card-head\"><div><h2>{T("Fluxo de receitas e despesas")}</h2><div class=\"card-sub\">{T("Como as receitas do mês se distribuíram pelas despesas.")}</div></div></div>");
            sb.AppendLine("<div id=\"sankey\" class=\"sankey\"></div>");
            sb.AppendLine("</section>");
        }

        // ── Saldos por conta ──
        if (d.AccountBalancesAtPeriod.Count > 0)
        {
            sb.AppendLine("<section class=\"card\">");
            sb.AppendLine($"<div class=\"card-head\"><div><h2>{T("Saldos por conta")}</h2><div class=\"card-sub\">{T("Saldo de cada conta no fim do período.")}</div></div></div>");
            sb.AppendLine($"<table><thead><tr><th>{T("Conta")}</th><th class=\"r\">{T("Saldo")}</th></tr></thead><tbody>");
            foreach (var a in d.AccountBalancesAtPeriod)
            {
                var logoUrl = AccountLogoUrl(a.LogoDomain, logoDevToken);
                var initial = string.IsNullOrWhiteSpace(a.Name) ? "?" : a.Name.Trim()[..1].ToUpper(culture);
                var logo = logoUrl != null
                    ? $"<img class=\"acc-logo\" src=\"{H(logoUrl)}\" alt=\"\"/>"
                    : $"<span class=\"acc-logo acc-initial\">{H(initial)}</span>";
                sb.AppendLine($"<tr><td><span class=\"name-cell\">{logo}{H(a.Name)}</span></td><td class=\"r num strong{(a.Balance < 0 ? " neg" : "")}\">{Money(a.Balance, a.Currency)}</td></tr>");
            }
            sb.AppendLine("</tbody></table></section>");
        }

        // ── Tendência mensal (linha + barras em tiles) ──
        if (d.MonthlyTrend.Count > 0)
        {
            sb.AppendLine("<section class=\"card\">");
            sb.AppendLine($"<div class=\"card-head\"><div><h2>{T("Tendência mensal")}</h2><div class=\"card-sub\">{T("Receitas e despesas dos últimos meses.")}</div></div>");
            sb.AppendLine($"<div class=\"chart-legend\"><span class=\"item\"><span class=\"dot\" style=\"background:#15803d\"></span>{T("Receitas")}</span><span class=\"item\"><span class=\"dot\" style=\"background:#dc2626\"></span>{T("Despesas")}</span></div></div>");
            sb.AppendLine($"<div class=\"tile\"><div class=\"tile-title\">{T("Evolução")}</div><div class=\"chart-box\"><canvas id=\"cTrend\"></canvas></div></div>");
            sb.AppendLine($"<div class=\"tile\"><div class=\"tile-title\">{T("Receitas vs. despesas")}</div><div class=\"chart-box\"><canvas id=\"cBar\"></canvas></div></div>");
            sb.AppendLine("</section>");
        }

        sb.AppendLine($"<footer class=\"report-footer\"><span>{T("Gerado automaticamente pelo FinoraFlow")}</span><span>{T("Relatório de {0} de {1}", H(monthName), year)}</span></footer>");

        AppendChartData(sb, cur, incItems, expItems, xTicks: 7, d.MonthlyTrend);
        return sb.ToString();
    }

    private static List<CatItem> CategoryItems(IEnumerable<(TransactionCategory Category, string Name, decimal Amount, decimal Percentage)> categories)
    {
        var list = categories.ToList();
        var colors = DonutColors(list.Select(x => x.Category));
        return list.Select((x, i) => new CatItem(x.Name, x.Amount, x.Percentage, colors[i])).ToList();
    }

    private static void AppendDocumentHead(StringBuilder sb)
    {
        sb.AppendLine($"<!DOCTYPE html><html lang=\"{Current}\"><head><meta charset=\"utf-8\"/>");
        sb.AppendLine("<link rel=\"preconnect\" href=\"https://fonts.googleapis.com\"/><link rel=\"preconnect\" href=\"https://fonts.gstatic.com\" crossorigin/>");
        sb.AppendLine("<link rel=\"stylesheet\" href=\"https://fonts.googleapis.com/css2?family=Plus+Jakarta+Sans:wght@400;500;600;700&display=swap\"/>");
        sb.Append("<style>").Append(ReportCss).AppendLine("</style>");
        sb.AppendLine("<script src=\"https://cdn.jsdelivr.net/npm/chart.js@4.4.1/dist/chart.umd.min.js\"></script>");
        sb.AppendLine("</head><body>");
    }

    /// <summary>Dados dos gráficos (objeto <c>D</c>) + script. <paramref name="xTicks"/> = máximo de rótulos no eixo dos meses.</summary>
    private static void AppendChartData(StringBuilder sb, string cur, IReadOnlyList<CatItem> incItems, IReadOnlyList<CatItem> expItems, int xTicks, IReadOnlyList<MonthlyTrendDto> trend)
    {
        var data = new
        {
            currency = cur,
            xTicks,
            locale = Culture.Name,
            t = new { income = T("Receitas"), expenses = T("Despesas"), totalIncome = T("Total receitas") },
            inc = new { labels = incItems.Select(x => x.Name), data = incItems.Select(x => (double)x.Amount), colors = incItems.Select(x => x.Color) },
            exp = new { labels = expItems.Select(x => x.Name), data = expItems.Select(x => (double)x.Amount), colors = expItems.Select(x => x.Color) },
            trend = new
            {
                labels = trend.Select(x => x.Label),
                income = trend.Select(x => (double)x.Income),
                expenses = trend.Select(x => (double)x.Expenses),
                years = trend.Select(x => x.Year),
            },
        };
        sb.Append("<script>const D=").Append(JsonSerializer.Serialize(data, JsonHtmlSafe)).AppendLine(";");
        sb.Append(ReportJs).AppendLine("</script></body></html>");
    }

    private static void AppendMembersCard(StringBuilder sb, IReadOnlyList<MemberRow> memberBreakdown, string cur)
    {
        var colors = new List<string>();
        var ci = 0;
        foreach (var r in memberBreakdown)
            colors.Add(r.Name == T("Sem responsável") ? "#94a3b8" : SeriesLight[ci++ % SeriesLight.Length]);
        var totalExp = memberBreakdown.Sum(r => r.Expenses);

        sb.AppendLine("<section class=\"card\">");
        sb.AppendLine($"<div class=\"card-head\"><div><h2>{T("Por membro")}</h2><div class=\"card-sub\">{T("Receitas e despesas atribuídas a cada responsável.")}</div></div></div>");
        sb.AppendLine($"<table><thead><tr><th>{T("Membro")}</th><th class=\"r\">{T("Receitas")}</th><th class=\"r\">{T("Despesas")}</th><th class=\"r\">{T("Saldo")}</th></tr></thead><tbody>");
        for (var i = 0; i < memberBreakdown.Count; i++)
        {
            var r = memberBreakdown[i];
            sb.AppendLine(
                $"<tr><td><span class=\"name-cell\"><span class=\"dot\" style=\"background:{colors[i]}\"></span>{H(r.Name)}</span></td>" +
                $"<td class=\"r num\">{Money(r.Income, cur)}</td>" +
                $"<td class=\"r num\">{Money(r.Expenses, cur)}</td>" +
                $"<td class=\"r num strong{(r.Savings < 0 ? " neg" : "")}\">{Money(r.Savings, cur)}</td></tr>");
        }
        sb.AppendLine("</tbody></table>");

        if (totalExp > 0)
        {
            sb.AppendLine($"<div class=\"split\"><div class=\"micro\">{T("Repartição das despesas")}</div><div class=\"split-bar\">");
            for (var i = 0; i < memberBreakdown.Count; i++)
            {
                if (memberBreakdown[i].Expenses <= 0) continue;
                var pct = ((double)(memberBreakdown[i].Expenses / totalExp) * 100).ToString("0.##", CultureInfo.InvariantCulture);
                sb.AppendLine($"<div style=\"width:{pct}%;background:{colors[i]}\"></div>");
            }
            sb.AppendLine("</div><div class=\"split-legend\">");
            for (var i = 0; i < memberBreakdown.Count; i++)
            {
                var r = memberBreakdown[i];
                if (r.Expenses <= 0) continue;
                sb.AppendLine($"<span class=\"item\"><span class=\"dot\" style=\"background:{colors[i]}\"></span>{H(r.Name)} <span class=\"muted num\">{Pct(r.Expenses / totalExp * 100m)}</span></span>");
            }
            sb.AppendLine("</div></div>");
        }
        sb.AppendLine("</section>");
    }

    /// <summary>
    /// Cartão de categorias: donut (total ao centro) + legenda HTML (ponto, nome, valor, %).
    /// Com muitas categorias, o donut fica por cima (título + donut nunca se separam) e a legenda em 2 colunas pode continuar na página seguinte.
    /// </summary>
    private static void AppendCategoryCard(StringBuilder sb, string title, string subtitle, string canvasId, IReadOnlyList<CatItem> items, string currency, string emptyText)
    {
        var head = $"<div class=\"card-head\"><div><h2>{H(title)}</h2><div class=\"card-sub\">{H(subtitle)}</div></div></div>";
        if (items.Count == 0)
        {
            sb.AppendLine($"<section class=\"card\">{head}<div class=\"empty\">{H(emptyText)}</div></section>");
            return;
        }

        var total = items.Sum(x => x.Amount);
        var chart = $"<div class=\"donut-chart\"><canvas id=\"{canvasId}\"></canvas><div class=\"donut-center\"><span class=\"micro\">{T("Total")}</span><span class=\"donut-center-value num\">{Money(total, currency)}</span></div></div>";
        var stacked = items.Count > 10;

        var legend = new StringBuilder();
        legend.Append(stacked ? "<ul class=\"legend legend--cols\">" : "<ul class=\"legend\">");
        foreach (var it in items)
            legend.Append($"<li><span class=\"dot\" style=\"background:{it.Color}\"></span><span class=\"legend-name\">{H(it.Name)}</span><span class=\"legend-val num\">{Money(it.Amount, currency)}</span><span class=\"legend-pct num\">{Pct(it.Percentage)}</span></li>");
        legend.Append("</ul>");

        if (stacked)
            sb.AppendLine($"<section class=\"card card-breakable donut--stacked\"><div class=\"keep-together\">{head}{chart}</div>{legend}</section>");
        else
            sb.AppendLine($"<section class=\"card\">{head}<div class=\"donut\">{chart}{legend}</div></section>");
    }

    /// <summary>Valor com sinal explícito ("+1 240,00 €" / "−80,00 €").</summary>
    private static string SignedMoney(decimal v, string currency)
        => v > 0 ? "+" + Money(v, currency) : v < 0 ? "−" + Money(-v, currency) : Money(0m, currency);

    private static string SignedPct(decimal v)
        => v > 0 ? "+" + Pct(v) : v < 0 ? "−" + Pct(-v) : Pct(0m);

    private static void AppendNetWorthCard(StringBuilder sb, NetWorthReportSection nw, string cur, DateOnly end, string title, string? vsLabel)
    {
        sb.AppendLine("<section class=\"card\">");
        sb.AppendLine($"<div class=\"card-head\"><div><h2>{H(title)}</h2><div class=\"card-sub\">{T("Contas, investimentos e bens e valores a {0}.", $"{end.Day:00}/{end.Month:00}/{end.Year}")}</div></div></div>");

        var total = nw.Total;
        var delta = total - nw.PreviousTotal;
        sb.Append($"<div class=\"nw-top\"><span class=\"nw-total num\">{Money(total, cur)}</span>");
        if (vsLabel != null && (nw.PreviousTotal != 0m || delta != 0m))
        {
            var pctTxt = nw.PreviousTotal != 0m ? $" ({SignedPct(delta / Math.Abs(nw.PreviousTotal) * 100m)})" : "";
            var cls = delta > 0 ? "badge--success" : delta < 0 ? "badge--danger" : "badge--neutral";
            sb.Append($"<span class=\"nw-delta\"><span class=\"badge {cls} num\">{SignedMoney(delta, cur)}{pctTxt}</span><span>{H(vsLabel)}</span></span>");
        }
        sb.AppendLine("</div>");

        // Cores = ordem da paleta categórica clara (igual ao dashboard da app).
        var parts = new (string Label, decimal Value, string Color)[]
        {
            (T("Contas"), nw.Accounts, SeriesLight[0]),
            (T("Investimentos"), nw.Investments, SeriesLight[1]),
            (T("Bens e valores"), nw.Assets, SeriesLight[2]),
        };
        var positive = parts.Sum(p => Math.Max(0m, p.Value));
        if (positive > 0m)
        {
            sb.Append("<div class=\"alloc-bar\">");
            foreach (var p in parts.Where(p => p.Value > 0m))
                sb.Append($"<div style=\"width:{((double)(p.Value / positive) * 100).ToString("0.##", CultureInfo.InvariantCulture)}%;background:{p.Color}\"></div>");
            sb.AppendLine("</div>");
        }
        else sb.AppendLine("<div style=\"height:14px\"></div>");

        sb.Append("<div class=\"alloc\">");
        foreach (var p in parts)
        {
            var pct = total != 0m ? Pct(p.Value / total * 100m) : Pct(0m);
            sb.Append($"<div><div class=\"micro\"><span class=\"dot\" style=\"background:{p.Color}\"></span>{H(p.Label)}</div><div class=\"alloc-val num\">{Money(p.Value, cur)}<span class=\"alloc-pct\">{pct}</span></div></div>");
        }
        sb.AppendLine("</div>");

        if (nw.Revaluations.Count > 0)
        {
            sb.Append("<ul class=\"notes\">");
            foreach (var r in nw.Revaluations)
                sb.Append($"<li>{T("{0} reavaliado:", H(r.Name))} <span class=\"num\">{Money(r.Value, cur)}</span></li>");
            sb.AppendLine("</ul>");
        }
        sb.AppendLine("</section>");
    }

    private sealed record InvestmentCardTexts(string Subtitle, string Result, string Deposits, string NoGainers, string NoLosers);

    private static void AppendInvestmentsCard(StringBuilder sb, InvestmentsReportSection inv, string cur, InvestmentCardTexts texts)
    {
        sb.AppendLine("<section class=\"card\">");
        sb.AppendLine($"<div class=\"card-head\"><div><h2>{T("Investimentos")}</h2><div class=\"card-sub\">{H(texts.Subtitle)}</div></div></div>");
        sb.Append("<div class=\"stats\">");

        var cashSub = inv.UninvestedCash > 0m ? $"<span>{T("+ {0} em fundos livres", Money(inv.UninvestedCash, cur))}</span>" : "";
        sb.Append($"<div class=\"stat\"><div class=\"micro\">{T("Valor de mercado")}</div><div class=\"stat-val num\">{Money(inv.Value, cur)}</div><div class=\"stat-sub num\">{cashSub}</div></div>");
        sb.Append($"<div class=\"stat\"><div class=\"micro\">{T("Investido")}</div><div class=\"stat-val num\">{Money(inv.Cost, cur)}</div><div class=\"stat-sub\"><span>{T("Custo das posições")}</span></div></div>");

        var cls = inv.Change > 0 ? "pos" : inv.Change < 0 ? "neg" : "";
        var badge = inv.ChangePct is { } p
            ? $"<span class=\"badge {(p > 0 ? "badge--success" : p < 0 ? "badge--danger" : "badge--neutral")} num\">{SignedPct(p)}</span>"
            : "";
        sb.Append($"<div class=\"stat\"><div class=\"micro\">{H(texts.Result)}</div><div class=\"stat-val num {cls}\">{SignedMoney(inv.Change, cur)}</div><div class=\"stat-sub\">{badge}</div></div>");

        var depSub = inv.NetDeposits == 0m ? $"<span>{T("Sem depósitos")}</span>" : inv.NetDeposits > 0m ? $"<span>{T("Entradas líquidas")}</span>" : $"<span>{T("Levantamentos líquidos")}</span>";
        sb.Append($"<div class=\"stat\"><div class=\"micro\">{H(texts.Deposits)}</div><div class=\"stat-val num\">{Money(inv.NetDeposits, cur)}</div><div class=\"stat-sub\">{depSub}</div></div>");
        sb.AppendLine("</div>");

        if (inv.Gainers.Count > 0 || inv.Losers.Count > 0)
        {
            sb.Append("<div class=\"movers\">");
            AppendMovers(sb, T("Maiores subidas"), inv.Gainers, cur, texts.NoGainers);
            AppendMovers(sb, T("Maiores descidas"), inv.Losers, cur, texts.NoLosers);
            sb.AppendLine("</div>");
        }
        var note = (inv.Realized, inv.Dividends) switch
        {
            (0m, 0m) => null,
            (_, 0m) => T("O resultado inclui {0} de vendas.", SignedMoney(inv.Realized, cur)),
            (0m, _) => T("O resultado inclui {0} de dividendos.", SignedMoney(inv.Dividends, cur)),
            _ => T("O resultado inclui {0} de vendas e {1} de dividendos.", SignedMoney(inv.Realized, cur), SignedMoney(inv.Dividends, cur)),
        };
        if (note != null)
            sb.AppendLine($"<ul class=\"notes\"><li>{H(note)}</li></ul>");
        sb.AppendLine("</section>");
    }

    private static void AppendMovers(StringBuilder sb, string title, IReadOnlyList<InvestmentMoverItem> items, string cur, string emptyText)
    {
        sb.Append($"<div><div class=\"micro\">{H(title)}</div>");
        if (items.Count == 0)
        {
            sb.Append($"<div class=\"empty\">{H(emptyText)}</div></div>");
            return;
        }
        sb.Append("<ul class=\"mover-list\">");
        foreach (var m in items)
        {
            var sym = !string.IsNullOrWhiteSpace(m.Symbol) && !string.Equals(m.Symbol, m.Name, StringComparison.OrdinalIgnoreCase)
                ? $"<span class=\"mover-sym\">{H(m.Symbol)}</span>" : "";
            var cls = m.Change > 0 ? "pos" : "neg";
            var pct = m.ChangePct is { } p ? SignedPct(p) : "";
            sb.Append($"<li><span class=\"mover-name\">{H(m.Name)}{sym}</span><span class=\"mover-val num {cls}\">{SignedMoney(m.Change, cur)}</span><span class=\"mover-pct num\">{pct}</span></li>");
        }
        sb.Append("</ul></div>");
    }

    private static string Kpi(string label, decimal value, string currency, string footHtml)
        => $"<div class=\"kpi\"><div class=\"micro\">{H(label)}</div><div class=\"kpi-val num\">{Money(value, currency)}</div><div class=\"kpi-foot\">{footHtml}</div></div>";

    /// <summary>Badge de variação face ao mês anterior (verde = favorável; nas despesas, descer é favorável).</summary>
    private static string DeltaBadge(decimal current, decimal? previous, bool higherIsGood, string vsLabel)
    {
        if (previous is not { } p || p <= 0)
            return $"<span>{T("Sem mês anterior para comparar")}</span>";
        var delta = (current - p) / p * 100m;
        if (Math.Abs(delta) < 0.05m)
            return $"<span class=\"badge badge--neutral\">{Pct(0m)}</span><span>{H(vsLabel)}</span>";
        var good = delta > 0 == higherIsGood;
        var sign = delta > 0 ? "+" : "−";
        return $"<span class=\"badge {(good ? "badge--success" : "badge--danger")}\">{sign}{Pct(Math.Abs(delta))}</span><span>{H(vsLabel)}</span>";
    }

    private static string MonthShort(int month) => Culture.DateTimeFormat.GetAbbreviatedMonthName(month).TrimEnd('.') + ".";

    private static readonly CultureInfo PtPt = CultureInfo.GetCultureInfo("pt-PT");
    /// <summary>Inglês com € e datas dia/mês — o mesmo locale da app (LOCALE em src/i18n).</summary>
    private static readonly CultureInfo EnIe = CultureInfo.GetCultureInfo("en-IE");
    private static CultureInfo Culture => Current == En ? EnIe : PtPt;

    /// <summary>
    /// Valor monetário no idioma do relatório, independente da cultura da máquina (no servidor Linux a cultura por
    /// defeito daria "2,250.00"). Milhares sempre separados, igual à app (`PT_GROUPING`) e ao `fmt()` JS:
    /// "1 234,56 €" (pt) / "€1,234.56" (en). Outras moedas mantêm o código ("1 234,56 USD").
    /// </summary>
    public static string Money(decimal value, string currency)
    {
        if (!string.Equals(currency, "EUR", StringComparison.OrdinalIgnoreCase))
            return $"{value.ToString("N2", Culture)} {currency}";
        if (Current == En)
            return $"{(value < 0 ? "-" : "")}€{Math.Abs(value).ToString("N2", EnIe)}";
        return $"{value.ToString("N2", PtPt)} €";
    }

    /// <summary>Percentagem no idioma do relatório ("55,6%" / "55.6%").</summary>
    public static string Pct(decimal value) => $"{value.ToString("N1", Culture)}%";
}
