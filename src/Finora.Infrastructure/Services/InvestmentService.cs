using System.Globalization;
using Finora.Application.DTOs.Investment;
using Finora.Application.Interfaces;
using Finora.Domain.Entities;
using Finora.Domain.Enums;
using Finora.Infrastructure.Persistence;
using Finora.Infrastructure.Services.MarketData;

namespace Finora.Infrastructure.Services;

public class InvestmentService : IInvestmentService
{
    private readonly IInvestmentRepository _investmentRepository;
    private readonly IInstrumentQuoteRepository _quoteRepository;
    private readonly IUserRepository _userRepository;
    private readonly IFxRateService _fxRateService;
    private readonly IMarketDataProvider _marketDataProvider;
    private readonly IMarketDataRefreshService _refreshService;
    private readonly IAccountRepository _accountRepository;

    public InvestmentService(
        IInvestmentRepository investmentRepository,
        IInstrumentQuoteRepository quoteRepository,
        IUserRepository userRepository,
        IFxRateService fxRateService,
        IMarketDataProvider marketDataProvider,
        IMarketDataRefreshService refreshService,
        IAccountRepository accountRepository)
    {
        _investmentRepository = investmentRepository;
        _quoteRepository = quoteRepository;
        _userRepository = userRepository;
        _fxRateService = fxRateService;
        _marketDataProvider = marketDataProvider;
        _refreshService = refreshService;
        _accountRepository = accountRepository;
    }

    public async Task<IReadOnlyList<InvestmentHoldingDto>> GetByHouseholdAsync(Guid householdId, Guid userId, CancellationToken cancellationToken = default)
    {
        if (!await UserBelongsToHouseholdAsync(userId, householdId, cancellationToken))
            return Array.Empty<InvestmentHoldingDto>();

        var holdings = await _investmentRepository.GetByHouseholdIdAsync(householdId, cancellationToken);
        if (holdings.Count == 0) return Array.Empty<InvestmentHoldingDto>();

        var quotes = await GetQuoteMapAsync(holdings.Select(h => h.ProviderSymbol), cancellationToken);
        var rates = await _fxRateService.GetRatesToEurAsync(cancellationToken);
        var splits = await GetSplitsMapAsync(holdings.Select(h => h.ProviderSymbol), cancellationToken);
        var dividends = DividendsByHolding(await SafeGetDividendsAsync(householdId, cancellationToken));
        var fxFee = await SafeGetBrokerFxFeeAsync(householdId, cancellationToken);
        return holdings.Select(h => ToDto(h, quotes.GetValueOrDefault(h.ProviderSymbol), rates, splits.GetValueOrDefault(h.ProviderSymbol) ?? NoSplits, fxFee, dividends.GetValueOrDefault(h.Id))).ToList();
    }

    public async Task<InvestmentHoldingDto?> GetByIdAsync(Guid id, Guid userId, CancellationToken cancellationToken = default)
    {
        var holding = await _investmentRepository.GetByIdAsync(id, cancellationToken);
        if (holding == null) return null;
        if (!await UserBelongsToHouseholdAsync(userId, holding.HouseholdId, cancellationToken)) return null;
        return await BuildDtoAsync(holding, cancellationToken);
    }

    public async Task<InvestmentHoldingDto?> AddTransactionAsync(AddTransactionRequest request, Guid householdId, Guid userId, CancellationToken cancellationToken = default)
    {
        if (!await UserBelongsToHouseholdAsync(userId, householdId, cancellationToken)) return null;

        var symbol = request.Symbol.Trim().ToUpperInvariant();
        var providerSymbol = string.IsNullOrWhiteSpace(request.ProviderSymbol)
            ? YahooSymbolMap.ToYahoo(symbol, request.MicCode.Trim())
            : request.ProviderSymbol.Trim();

        var holding = await _investmentRepository.GetByProviderSymbolAsync(householdId, providerSymbol, cancellationToken);
        if (holding == null)
        {
            holding = new InvestmentHolding
            {
                Id = Guid.NewGuid(),
                Symbol = symbol,
                Exchange = request.Exchange.Trim(),
                ProviderSymbol = providerSymbol,
                Name = request.Name.Trim(),
                LogoDomain = string.IsNullOrWhiteSpace(request.LogoDomain) ? null : request.LogoDomain.Trim(),
                Currency = string.IsNullOrWhiteSpace(request.Currency) ? "EUR" : request.Currency.Trim().ToUpperInvariant(),
                Type = request.Type,
                HouseholdId = householdId,
                CreatedAt = DateTime.UtcNow
            };
            await _investmentRepository.CreateAsync(holding, cancellationToken);
        }

        var txDate = ToUtc(request.Date);
        var isEur = string.Equals(holding.Currency, "EUR", StringComparison.OrdinalIgnoreCase);
        var fxRate = isEur ? 1m : await _fxRateService.GetRateToEurAsync(holding.Currency, txDate, cancellationToken);

        await _investmentRepository.AddTransactionAsync(new InvestmentTransaction
        {
            Id = Guid.NewGuid(),
            InvestmentHoldingId = holding.Id,
            Operation = request.Operation,
            Date = txDate,
            Quantity = request.Quantity,
            UnitPrice = request.UnitPrice,
            Commission = request.Commission,
            FxRateToEur = fxRate,
            FxFeePercent = isEur ? 0m : request.FxFeePercent,
            CreatedAt = DateTime.UtcNow
        }, cancellationToken);

        // Best-effort: vai buscar já a cotação para o utilizador ver valor de imediato.
        try { await _refreshService.RefreshSymbolsAsync(new[] { providerSymbol }, cancellationToken); }
        catch { /* o job diário recupera */ }

        var refreshed = await _investmentRepository.GetByIdAsync(holding.Id, cancellationToken);
        return refreshed == null ? null : await BuildDtoAsync(refreshed, cancellationToken);
    }

    public async Task<InvestmentHoldingDto?> UpdateTransactionAsync(Guid transactionId, UpdateTransactionRequest request, Guid userId, CancellationToken cancellationToken = default)
    {
        var tx = await _investmentRepository.GetTransactionByIdAsync(transactionId, cancellationToken);
        if (tx == null) return null;
        if (!await UserBelongsToHouseholdAsync(userId, tx.InvestmentHolding.HouseholdId, cancellationToken)) return null;

        var ccy = tx.InvestmentHolding.Currency;
        var isEur = string.Equals(ccy, "EUR", StringComparison.OrdinalIgnoreCase);
        var txDate = ToUtc(request.Date);

        tx.Operation = request.Operation;
        tx.Date = txDate;
        tx.Quantity = request.Quantity;
        tx.UnitPrice = request.UnitPrice;
        tx.Commission = request.Commission;
        tx.FxRateToEur = isEur ? 1m : await _fxRateService.GetRateToEurAsync(ccy, txDate, cancellationToken);
        tx.FxFeePercent = isEur ? 0m : request.FxFeePercent;
        tx.UpdatedAt = DateTime.UtcNow;
        await _investmentRepository.UpdateTransactionAsync(tx, cancellationToken);

        var holding = await _investmentRepository.GetByIdAsync(tx.InvestmentHoldingId, cancellationToken);
        return holding == null ? null : await BuildDtoAsync(holding, cancellationToken);
    }

    public async Task<InvestmentHoldingDto?> DeleteTransactionAsync(Guid transactionId, Guid userId, CancellationToken cancellationToken = default)
    {
        var tx = await _investmentRepository.GetTransactionByIdAsync(transactionId, cancellationToken);
        if (tx == null) return null;
        if (!await UserBelongsToHouseholdAsync(userId, tx.InvestmentHolding.HouseholdId, cancellationToken)) return null;

        var holdingId = tx.InvestmentHoldingId;
        await _investmentRepository.DeleteTransactionAsync(tx, cancellationToken);

        var holding = await _investmentRepository.GetByIdAsync(holdingId, cancellationToken);
        if (holding == null) return null;

        // Posição sem transações deixa de existir.
        if (holding.Transactions.Count == 0)
        {
            await _investmentRepository.DeleteAsync(holding, cancellationToken);
            return null;
        }
        return await BuildDtoAsync(holding, cancellationToken);
    }

    public async Task<bool> DeleteAsync(Guid id, Guid userId, CancellationToken cancellationToken = default)
    {
        var holding = await _investmentRepository.GetByIdAsync(id, cancellationToken);
        if (holding == null) return false;
        if (!await UserBelongsToHouseholdAsync(userId, holding.HouseholdId, cancellationToken)) return false;
        await _investmentRepository.DeleteAsync(holding, cancellationToken);
        return true;
    }

    public async Task<IReadOnlyList<InstrumentSearchResultDto>> SearchAsync(string query, CancellationToken cancellationToken = default)
    {
        var results = await _marketDataProvider.SearchAsync(query, cancellationToken);

        // Domínio da marca via Logo.dev (só ações; ETFs usam o mapa de emissores no frontend).
        // Dedup por nome para minimizar chamadas.
        var domainByName = new System.Collections.Concurrent.ConcurrentDictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var stockNames = results
            .Where(r => r.Type == InstrumentType.Stock && !string.IsNullOrWhiteSpace(r.Name))
            .Select(r => r.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        await Task.WhenAll(stockNames.Select(async name =>
            domainByName[name] = await _marketDataProvider.ResolveBrandDomainAsync(CleanCompanyName(name), cancellationToken)));

        return results.Select(r => new InstrumentSearchResultDto
        {
            Symbol = r.Symbol,
            Name = r.Name,
            Exchange = r.Exchange,
            MicCode = r.MicCode,
            Currency = r.Currency,
            Type = r.Type,
            ProviderSymbol = r.ProviderSymbol,
            LogoDomain = r.Type == InstrumentType.Stock && domainByName.TryGetValue(r.Name, out var d) ? d : null
        }).ToList();
    }

    /// <summary>Limpa o nome para a pesquisa de marca (remove "(TICKER)" e formas jurídicas comuns).</summary>
    private static string CleanCompanyName(string name)
    {
        var n = name;
        var p = n.IndexOf('(');
        if (p > 0) n = n[..p];
        return n.Trim();
    }

    // Cooldown server-side do refresh manual por agregado: o botão do cliente já trava 10 min, mas isto
    // fecha o bypass (limpar localStorage / outro dispositivo) e evita martelar o Yahoo. Em memória.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, DateTime> _lastRefreshByHousehold = new();
    private static readonly TimeSpan RefreshCooldown = TimeSpan.FromSeconds(60);

    public async Task<IReadOnlyList<InvestmentHoldingDto>> RefreshHouseholdQuotesAsync(Guid householdId, Guid userId, CancellationToken cancellationToken = default)
    {
        if (!await UserBelongsToHouseholdAsync(userId, householdId, cancellationToken))
            return Array.Empty<InvestmentHoldingDto>();

        var now = DateTime.UtcNow;
        if (!_lastRefreshByHousehold.TryGetValue(householdId, out var last) || now - last >= RefreshCooldown)
        {
            var holdings = await _investmentRepository.GetByHouseholdIdAsync(householdId, cancellationToken);
            await _refreshService.RefreshSymbolsAsync(holdings.Select(h => h.ProviderSymbol), cancellationToken);
            _lastRefreshByHousehold[householdId] = now;
        }
        // Dentro do cooldown devolve na mesma os DTOs atuais (cotações da BD) — sem chamada externa.
        return await GetByHouseholdAsync(householdId, userId, cancellationToken);
    }

    public async Task<InvestmentHistoryDto> GetHouseholdHistoryAsync(Guid householdId, Guid userId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken = default)
    {
        if (!await UserBelongsToHouseholdAsync(userId, householdId, cancellationToken)) return new InvestmentHistoryDto();
        var holdings = await _investmentRepository.GetByHouseholdIdAsync(householdId, cancellationToken);
        return await BuildHistoryAsync(holdings, from, to, cancellationToken);
    }

    public async Task<InvestmentHistoryDto?> GetHoldingHistoryAsync(Guid holdingId, Guid userId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken = default)
    {
        var holding = await _investmentRepository.GetByIdAsync(holdingId, cancellationToken);
        if (holding == null) return null;
        if (!await UserBelongsToHouseholdAsync(userId, holding.HouseholdId, cancellationToken)) return null;
        return await BuildHistoryAsync(new[] { holding }, from, to, cancellationToken);
    }

    public async Task<InstrumentPriceHistoryDto> GetInstrumentHistoryAsync(string providerSymbol, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        var dto = new InstrumentPriceHistoryDto();
        if (string.IsNullOrWhiteSpace(providerSymbol)) return dto;

        var prices = await _marketDataProvider.GetHistoryAsync(providerSymbol.Trim(), from, to, cancellationToken);
        dto.Points = prices
            .Select(p => new InstrumentPricePointDto { Date = p.Date.ToString("yyyy-MM-dd"), Value = p.Close })
            .ToList();
        return dto;
    }

    /// <summary>Estado pré-calculado de uma posição para amostrar o valor a qualquer data.</summary>
    private sealed class HoldingSeries
    {
        public InvestmentHolding Holding = null!;
        public List<(DateOnly Date, decimal Qty, decimal InvestedEur)> Steps = new();
        public IReadOnlyList<PricePoint> Prices = Array.Empty<PricePoint>();
        public IReadOnlyList<StockSplit> Splits = Array.Empty<StockSplit>();
        public List<(DateOnly Date, decimal Rate)> Fx = new();
        public decimal FxFallback = 1m;
        /// <summary>Fator da taxa de câmbio da corretora sobre o valor (1 em EUR) — ver PositionMath.SellFxFeeFactor.</summary>
        public decimal FxFeeFactor = 1m;
        public decimal CurrentInvestedEur;
        public decimal? CurrentValueEur;
    }

    private async Task<InvestmentHistoryDto> BuildHistoryAsync(IReadOnlyList<InvestmentHolding> holdings, DateOnly? fromOpt, DateOnly? toOpt, CancellationToken cancellationToken)
    {
        var result = new InvestmentHistoryDto();
        var withTx = holdings.Where(h => h.Transactions.Count > 0).ToList();
        if (withTx.Count == 0) return result;

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var earliest = withTx.SelectMany(h => h.Transactions).Min(t => DateOnly.FromDateTime(t.Date));
        // Período fixo (ex.: 5A) → mostra o intervalo completo, mesmo a 0 antes da 1ª compra (igual ao património).
        // "Tudo" (from vazio) → começa na 1ª compra.
        var from = fromOpt ?? earliest;
        var to = toOpt ?? today;
        if (to > today) to = today;
        if (to < from) to = from;

        var prepared = await PrepareSeriesAsync(withTx, from, to, cancellationToken);

        var totalDays = to.DayNumber - from.DayNumber;
        var step = Math.Max(1, (int)Math.Ceiling((totalDays + 1) / 370.0));

        var points = new List<InvestmentHistoryPointDto>();
        for (var dn = from.DayNumber; dn <= to.DayNumber; dn += step)
            points.Add(AggregateAt(prepared, DateOnly.FromDayNumber(dn)));

        if (points.Count == 0 || points[^1].Date != to.ToString("yyyy-MM-dd"))
            points.Add(AggregateAt(prepared, to));

        // Âncora: o último ponto reflete exatamente o valor/custo atuais (consistência com o hero e a tabela).
        decimal anchorValue = 0m, anchorCost = 0m;
        foreach (var s in prepared)
        {
            anchorCost += s.CurrentInvestedEur;
            anchorValue += s.CurrentValueEur ?? s.CurrentInvestedEur;
        }
        points[^1].Value = anchorValue;
        points[^1].Cost = anchorCost;

        result.Points = points;
        return result;
    }

    /// <summary>
    /// Pré-calcula as séries (quantidade/custo por transação, fechos, câmbio, splits) de cada posição no intervalo.
    /// Histórico por SÍMBOLO e câmbio por MOEDA buscados uma só vez cada, em paralelo (cache do provider).
    /// Partilhado pelo gráfico de evolução e pelo relatório mensal.
    /// </summary>
    private async Task<List<HoldingSeries>> PrepareSeriesAsync(IReadOnlyList<InvestmentHolding> withTx, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var rates = await _fxRateService.GetRatesToEurAsync(cancellationToken);
        var quotes = await GetQuoteMapAsync(withTx.Select(h => h.ProviderSymbol), cancellationToken);
        // Todas as posições são do mesmo agregado → uma só leitura da taxa de conversão da corretora.
        var fxFee = await SafeGetBrokerFxFeeAsync(withTx[0].HouseholdId, cancellationToken);

        // Buscar histórico (por SÍMBOLO) e séries de câmbio (por MOEDA) uma só vez cada, em paralelo —
        // evita N+1 quando várias posições partilham símbolo/moeda (ex.: várias em USD).
        var symbols = withTx.Select(h => h.ProviderSymbol)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // Os fechos vêm na moeda da cotação, que pode não ser a do extrato (ex.: eToro regista tudo em USD).
        string PriceCurrency(InvestmentHolding h) => quotes.GetValueOrDefault(h.ProviderSymbol)?.Currency ?? h.Currency;
        var currencies = withTx.Select(PriceCurrency)
            .Where(c => !string.IsNullOrWhiteSpace(c) && !string.Equals(c, "EUR", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var priceTasks = symbols.ToDictionary(
            s => s,
            s => _marketDataProvider.GetHistoryAsync(s, from, to, cancellationToken),
            StringComparer.OrdinalIgnoreCase);
        var fxTasks = currencies.ToDictionary(
            c => c,
            c => _fxRateService.GetRateSeriesToEurAsync(c, from, to, cancellationToken),
            StringComparer.OrdinalIgnoreCase);
        var splitTasks = symbols.ToDictionary(
            s => s,
            s => _marketDataProvider.GetSplitsAsync(s, cancellationToken),
            StringComparer.OrdinalIgnoreCase);

        await Task.WhenAll(priceTasks.Values.Cast<Task>().Concat(fxTasks.Values).Concat(splitTasks.Values.Cast<Task>()));

        var emptyFx = new Dictionary<DateOnly, decimal>();
        var prepared = new List<HoldingSeries>();
        foreach (var h in withTx)
        {
            var prices = priceTasks.TryGetValue(h.ProviderSymbol, out var pt) ? pt.Result : (IReadOnlyList<PricePoint>)Array.Empty<PricePoint>();
            IReadOnlyDictionary<DateOnly, decimal> fxMap = fxTasks.TryGetValue(PriceCurrency(h), out var ft) ? ft.Result : emptyFx;
            var splits = splitTasks.TryGetValue(h.ProviderSymbol, out var stk) ? stk.Result : NoSplits;
            prepared.Add(BuildHoldingSeries(h, prices, fxMap, rates, quotes.GetValueOrDefault(h.ProviderSymbol), splits, fxFee));
        }
        return prepared;
    }

    public async Task<InvestmentPeriodDto?> GetPeriodAsync(Guid householdId, DateOnly start, DateOnly end, CancellationToken cancellationToken = default)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (end > today) end = today;
        if (start > end) start = end;

        var holdings = await _investmentRepository.GetByHouseholdIdAsync(householdId, cancellationToken);
        var deposits = await _investmentRepository.GetDepositsByHouseholdIdAsync(householdId, cancellationToken);
        var withTx = holdings
            .Where(h => h.Transactions.Any(t => DateOnly.FromDateTime(t.Date) <= end))
            .ToList();
        if (withTx.Count == 0 && !deposits.Any(d => DateOnly.FromDateTime(d.Date) <= end))
            return null;

        // Margem antes do início: se o fim do mês anterior calhar num fim de semana/feriado, há um fecho anterior.
        var prepared = withTx.Count > 0
            ? await PrepareSeriesAsync(withTx, start.AddDays(-10), end, cancellationToken)
            : new List<HoldingSeries>();

        var allTx = withTx.SelectMany(h => h.Transactions).ToList();
        var periodDividends = await SafeGetDividendsAsync(householdId, cancellationToken);
        var periodCashMoves = await SafeGetCashMovementsAsync(householdId, cancellationToken);
        // Dinheiro por investir à data — mesma regra do gráfico do Património (DashboardController.GetDailyBalance).
        decimal CashOn(DateOnly day)
        {
            var deps = deposits.Where(d => DateOnly.FromDateTime(d.Date) <= day).ToList();
            if (deps.Count == 0) return 0m;
            return BrokerCashMath.UninvestedCashEur(true, deps.Sum(d => d.Amount), allTx.Where(t => DateOnly.FromDateTime(t.Date) <= day),
                periodDividends.Where(v => DateOnly.FromDateTime(v.Date) <= day).Sum(v => v.NetEur),
                periodCashMoves.Where(m => DateOnly.FromDateTime(m.Date) <= day).Sum(m => m.Amount));
        }

        var s0 = AggregateAt(prepared, start);
        var s1 = AggregateAt(prepared, end);
        var dto = new InvestmentPeriodDto
        {
            StartValueEur = s0.Value,
            StartCostEur = s0.Cost,
            StartCashEur = CashOn(start),
            EndValueEur = s1.Value,
            EndCostEur = s1.Cost,
            EndCashEur = CashOn(end),
            NetDepositsEur = deposits
                .Where(d => DateOnly.FromDateTime(d.Date) > start && DateOnly.FromDateTime(d.Date) <= end)
                .Sum(d => d.Amount),
        };
        bool InPeriod(DateTime date) => DateOnly.FromDateTime(date) is var d && d > start && d <= end;
        var dividendsInPeriod = periodDividends.Where(v => InPeriod(v.Date)).ToList();
        dto.DividendsEur = dividendsInPeriod.Sum(v => v.NetEur);

        foreach (var s in prepared)
        {
            var one = new[] { s };
            var a = AggregateAt(one, start);
            var b = AggregateAt(one, end);
            var tradedInPeriod = s.Holding.Transactions.Any(t =>
            {
                var d = DateOnly.FromDateTime(t.Date);
                return d > start && d <= end;
            });
            // Realizado no período = realizado até ao fim − realizado até ao início.
            var ledgerStart = PositionMath.Compute(s.Holding.Transactions.Where(t => DateOnly.FromDateTime(t.Date) <= start), s.Splits);
            var ledgerEnd = PositionMath.Compute(s.Holding.Transactions.Where(t => DateOnly.FromDateTime(t.Date) <= end), s.Splits);
            var realized = ledgerEnd.RealizedGainEur - ledgerStart.RealizedGainEur;
            var realizedCost = ledgerEnd.RealizedCostEur - ledgerStart.RealizedCostEur;
            dto.RealizedEur += realized;
            dto.RealizedCostEur += realizedCost;
            dto.Holdings.Add(new InvestmentPeriodHoldingDto
            {
                HoldingId = s.Holding.Id,
                Name = s.Holding.Name,
                Symbol = s.Holding.Symbol,
                StartValueEur = a.Value,
                StartCostEur = a.Cost,
                EndValueEur = b.Value,
                EndCostEur = b.Cost,
                HeldInPeriod = a.Cost > 0m || b.Cost > 0m || tradedInPeriod,
                RealizedEur = realized,
                RealizedCostEur = realizedCost,
                DividendsEur = dividendsInPeriod.Where(v => v.HoldingId == s.Holding.Id).Sum(v => v.NetEur),
            });
        }
        return dto;
    }

    private static HoldingSeries BuildHoldingSeries(InvestmentHolding h, IReadOnlyList<PricePoint> prices, IReadOnlyDictionary<DateOnly, decimal> fxMap, IReadOnlyDictionary<string, decimal> rates, InstrumentQuote? quote, IReadOnlyList<StockSplit> splits, decimal householdFxFeePercent)
    {
        var s = new HoldingSeries { Prices = prices, Holding = h, Splits = splits };

        // Passos de quantidade/custo acumulados, por transação (ordenadas por data). As quantidades são
        // ajustadas a splits (escala atual) porque os preços do Yahoo já vêm ajustados. Sem splits → fator 1.
        decimal qty = 0m, avgCostEur = 0m, netAdjQty = 0m;
        foreach (var t in h.Transactions.OrderBy(t => t.Date).ThenBy(t => t.CreatedAt))
        {
            var adjQty = SplitMath.AdjustQuantity(t.Quantity, splits, DateOnly.FromDateTime(t.Date));
            if (t.Operation == InvestmentOperation.Buy)
            {
                var costEur = (t.Quantity * t.UnitPrice + t.Commission) * t.FxRateToEur * (1m + t.FxFeePercent / 100m);
                var newQty = qty + adjQty;
                avgCostEur = newQty != 0 ? (qty * avgCostEur + costEur) / newQty : 0m;
                qty = newQty;
                netAdjQty += adjQty;
            }
            else
            {
                qty -= adjQty;
                if (qty < 0) qty = 0m;
                netAdjQty -= adjQty;
            }
            s.Steps.Add((DateOnly.FromDateTime(t.Date), qty, qty * avgCostEur));
        }

        // Série de câmbio ordenada + fallback (taxa de hoje para a moeda).
        s.Fx = fxMap.Select(kv => (kv.Key, kv.Value)).OrderBy(x => x.Key).ToList();
        var priceCurrency = quote?.Currency ?? h.Currency;
        s.FxFallback = string.Equals(priceCurrency, "EUR", StringComparison.OrdinalIgnoreCase)
            ? 1m
            : (rates.TryGetValue(priceCurrency, out var r) ? r : 1m);

        s.FxFeeFactor = PositionMath.SellFxFeeFactor(h.Transactions, h.Currency, householdFxFeePercent);
        s.CurrentInvestedEur = qty * avgCostEur; // = quantidade líquida (ajustada) × custo médio (EUR)
        if (quote != null)
        {
            var quoteRate = rates.TryGetValue(quote.Currency, out var qr) ? qr : 1m;
            s.CurrentValueEur = Math.Max(0m, netAdjQty) * quote.Price * quoteRate * s.FxFeeFactor;
        }
        return s;
    }

    private static InvestmentHistoryPointDto AggregateAt(IReadOnlyList<HoldingSeries> series, DateOnly d)
    {
        decimal value = 0m, cost = 0m;
        foreach (var s in series)
        {
            // Estado (qty, investido) à data: último passo com Date <= d.
            decimal qty = 0m, investedEur = 0m;
            foreach (var st in s.Steps)
            {
                if (st.Date <= d) { qty = st.Qty; investedEur = st.InvestedEur; }
                else break;
            }
            if (qty <= 0m) continue;

            cost += investedEur;

            var price = PriceAsOf(s.Prices, d);
            if (price == null) { value += investedEur; continue; } // sem preço → mostra o custo

            var fx = FxAsOf(s.Fx, d, s.FxFallback);
            value += qty * price.Value * fx * s.FxFeeFactor; // valor líquido da taxa de câmbio da corretora
        }
        return new InvestmentHistoryPointDto { Date = d.ToString("yyyy-MM-dd"), Value = value, Cost = cost };
    }

    private static decimal? PriceAsOf(IReadOnlyList<PricePoint> prices, DateOnly d)
    {
        if (prices.Count == 0) return null;
        decimal? last = null;
        foreach (var p in prices)
        {
            if (p.Date <= d) last = p.Close;
            else break;
        }
        // Antes do 1º fecho disponível, usa o 1º (evita um degrau a 0 no início).
        return last ?? prices[0].Close;
    }

    private static decimal FxAsOf(IReadOnlyList<(DateOnly Date, decimal Rate)> fx, DateOnly d, decimal fallback)
    {
        if (fx.Count == 0) return fallback;
        decimal? last = null;
        foreach (var p in fx)
        {
            if (p.Date <= d) last = p.Rate;
            else break;
        }
        return last ?? fx[0].Rate;
    }

    /// <summary>
    /// Infere a taxa de conversão da corretora (dry-run da importação): para cada operação não-EUR compara o
    /// montante em € do extrato com o câmbio de referência do BCE da data (uma série por moeda, em cache).
    /// Best-effort: qualquer falha → null (a pré-visualização não depende disto).
    /// </summary>
    private async Task<FxFeeEstimateDto?> EstimateFxFeeAsync(List<BrokerFxSampleDto> samples, CancellationToken cancellationToken)
    {
        try
        {
            // Só códigos ISO-4217 válidos (o texto vem do cliente) e no máximo 10 moedas por pedido:
            // cada moeda é um pedido externo + uma entrada na cache de câmbios.
            var valid = samples
                .Where(x => x.Quantity > 0m && x.UnitPrice > 0m && x.AmountEur > 0m)
                .Select(x => (Sample: x, Date: DateOnly.FromDateTime(ParseDateOnly(x.Date)), Ccy: FxRateService.NormalizeCurrency(x.Currency)))
                .Where(x => x.Ccy != null && x.Ccy != "EUR")
                .Select(x => (x.Sample, x.Date, Ccy: x.Ccy!))
                .OrderByDescending(x => x.Date)
                .Take(500) // limita o trabalho em extratos muito longos (as mais recentes chegam)
                .ToList();
            if (valid.Count < FxFeeEstimator.MinSamples) return null;

            var percents = new List<decimal>();
            foreach (var group in valid.GroupBy(x => x.Ccy).Take(10))
            {
                var from = group.Min(x => x.Date);
                var to = group.Max(x => x.Date);
                var series = await _fxRateService.GetRateSeriesToEurAsync(group.Key, from.AddDays(-7), to, cancellationToken);
                var fx = series.OrderBy(kv => kv.Key).Select(kv => (Date: kv.Key, Rate: kv.Value)).ToList();
                if (fx.Count == 0) continue; // sem câmbio de referência não se infere nada
                foreach (var (sample, date, _) in group)
                {
                    var rate = FxAsOf(fx, date, 0m);
                    var pct = FxFeeEstimator.ImpliedFeePercent(sample.Operation, sample.Quantity, sample.UnitPrice, sample.AmountEur, rate);
                    if (pct.HasValue) percents.Add(pct.Value);
                }
            }

            var agg = FxFeeEstimator.Aggregate(percents);
            return agg is { } a ? new FxFeeEstimateDto { Percent = a.Percent, Source = "inferred", SampleSize = a.SampleSize } : null;
        }
        catch
        {
            return null;
        }
    }

    public async Task<InvestmentImportResultDto> ImportTradesAsync(BrokerImportRequest request, Guid householdId, Guid userId, bool dryRun, CancellationToken cancellationToken = default)
    {
        var result = new InvestmentImportResultDto { DryRun = dryRun, HasUnparsedRows = request.HasUnparsedRows };
        if (!await UserBelongsToHouseholdAsync(userId, householdId, cancellationToken))
        {
            result.Error = "Sem acesso a este agregado.";
            return result;
        }

        var items = request.Items ?? new List<BrokerTradeDto>();
        // Um extrato só com depósitos/dividendos (ex.: extrato de conta da DEGIRO) também é válido.
        if (items.Count == 0 && (request.Deposits?.Count ?? 0) == 0 && (request.Dividends?.Count ?? 0) == 0
            && (request.CashMovements?.Count ?? 0) == 0)
        {
            result.Error = "Não foram encontradas transações para importar.";
            return result;
        }
        result.Detected = items.Count;

        if (dryRun && request.FxSamples is { Count: > 0 })
            result.FxFeeEstimate = await EstimateFxFeeAsync(request.FxSamples, cancellationToken);

        // IDs já existentes neste agregado (para ignorar duplicados em reimportações).
        var existingHoldings = await _investmentRepository.GetByHouseholdIdAsync(householdId, cancellationToken);
        var dedup = new ImportDedup(existingHoldings.SelectMany(h => h.Transactions).Select(t => t.ExternalId));

        var holdingCache = new Dictionary<string, InvestmentHolding>(StringComparer.OrdinalIgnoreCase);
        var touchedSymbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Ordena por data para criar compras antes das vendas.
        var ordered = items
            .Select(t => (Trade: t, Date: ParseDateOnly(t.Date)))
            .OrderBy(x => x.Date)
            .ToList();

        foreach (var (trade, date) in ordered)
        {
            // Preços em pence (GBX) → libras, antes de qualquer cálculo.
            var (tradeCcy, divisor) = MinorUnits.Normalize(trade.Currency);
            trade.Currency = tradeCcy;
            trade.UnitPrice /= divisor;
            if (divisor != 1m) trade.FxRateToEur = null;

            var externalId = trade.ExternalId?.Trim() ?? string.Empty;
            var isDuplicate = !dedup.TryAdd(externalId);

            result.Items.Add(new InvestmentImportItemDto
            {
                ProviderSymbol = trade.ProviderSymbol,
                Name = string.IsNullOrWhiteSpace(trade.Name) ? trade.BaseSymbol : trade.Name,
                Operation = trade.Operation == InvestmentOperation.Buy ? "Compra" : "Venda",
                Date = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Quantity = trade.Quantity,
                UnitPrice = trade.UnitPrice,
                Currency = trade.Currency,
                Status = isDuplicate ? "duplicate" : "new",
            });

            if (isDuplicate) { result.Skipped++; continue; }
            result.Created++;

            if (dryRun) continue;

            var holding = await GetOrCreateHoldingForImportAsync(holdingCache, householdId, trade, cancellationToken);
            var isEur = string.Equals(trade.Currency, "EUR", StringComparison.OrdinalIgnoreCase);
            var fx = isEur ? 1m
                : (trade.FxRateToEur is > 0 ? trade.FxRateToEur.Value
                    : await _fxRateService.GetRateToEurAsync(trade.Currency, date, cancellationToken));

            await _investmentRepository.AddTransactionAsync(new InvestmentTransaction
            {
                Id = Guid.NewGuid(),
                InvestmentHoldingId = holding.Id,
                Operation = trade.Operation,
                Date = date,
                Quantity = trade.Quantity,
                UnitPrice = trade.UnitPrice,
                Commission = 0m,
                FxRateToEur = fx,
                FxFeePercent = 0m,
                ExternalId = string.IsNullOrEmpty(externalId) ? null : externalId,
                CreatedAt = DateTime.UtcNow,
            }, cancellationToken);

            // Usa o símbolo REAL da posição (já resolvido do ISIN), não o do extrato — senão o Yahoo não cota.
            touchedSymbols.Add(holding.ProviderSymbol);
        }

        if (!dryRun && touchedSymbols.Count > 0)
        {
            try { await _refreshService.RefreshSymbolsAsync(touchedSymbols, cancellationToken); }
            catch { /* o job diário recupera */ }
        }

        // Depósitos/levantamentos do extrato (dedup por ExternalId, tal como as transações).
        var deposits = request.Deposits ?? new List<BrokerDepositDto>();
        if (deposits.Count > 0)
        {
            var existingDepositIds = new HashSet<string>(
                (await _investmentRepository.GetDepositsByHouseholdIdAsync(householdId, cancellationToken))
                    .Select(d => d.ExternalId).Where(id => !string.IsNullOrEmpty(id))!,
                StringComparer.Ordinal);

            var toAdd = new List<InvestmentDeposit>();
            foreach (var dep in deposits)
            {
                var extId = dep.ExternalId?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(extId) && !existingDepositIds.Add(extId)) continue; // duplicado
                result.DepositsImported++;
                if (dryRun) continue;
                var depDate = ParseDateOnly(dep.Date);
                toAdd.Add(new InvestmentDeposit
                {
                    Id = Guid.NewGuid(),
                    HouseholdId = householdId,
                    Date = depDate,
                    Amount = await ToEurAsync(dep.Amount, dep.Currency, depDate, cancellationToken),
                    Currency = "EUR",
                    ExternalId = string.IsNullOrEmpty(extId) ? null : extId,
                    CreatedAt = DateTime.UtcNow,
                });
            }
            if (!dryRun && toAdd.Count > 0)
                await _investmentRepository.AddDepositsAsync(toAdd, cancellationToken);
        }

        // Dividendos (depois das transações, para já existirem as posições a que se associam).
        var dividends = request.Dividends ?? new List<BrokerDividendDto>();
        if (dividends.Count > 0)
            await ImportDividendsAsync(dividends, householdId, dryRun, result, cancellationToken);

        // Outros movimentos de caixa (juros, taxas, spinoffs) — só para os Fundos livres. Best-effort:
        // tabela em falta (migração por aplicar) não falha a importação.
        var cashMovements = request.CashMovements ?? new List<BrokerCashMovementDto>();
        if (cashMovements.Count > 0)
            await ImportCashMovementsAsync(cashMovements, householdId, dryRun, result, cancellationToken);

        return result;
    }

    private async Task ImportCashMovementsAsync(List<BrokerCashMovementDto> movements, Guid householdId, bool dryRun,
        InvestmentImportResultDto result, CancellationToken cancellationToken)
    {
        try
        {
            var existing = new HashSet<string>(
                (await _investmentRepository.GetCashMovementsByHouseholdIdAsync(householdId, cancellationToken))
                    .Select(m => m.ExternalId).Where(id => !string.IsNullOrEmpty(id))!,
                StringComparer.Ordinal);

            var toAdd = new List<InvestmentCashMovement>();
            foreach (var m in movements)
            {
                if (m.Amount == 0m) continue;
                var extId = m.ExternalId?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(extId) && !existing.Add(extId)) continue; // duplicado
                result.CashMovementsImported++;
                if (dryRun) continue;
                var kind = (m.Kind ?? "other").Trim().ToLowerInvariant();
                if (kind is not ("interest" or "fee" or "spinoff" or "other")) kind = "other";
                var description = m.Description?.Trim();
                var moveDate = ParseDateOnly(m.Date);
                toAdd.Add(new InvestmentCashMovement
                {
                    Id = Guid.NewGuid(),
                    HouseholdId = householdId,
                    Date = moveDate,
                    Amount = await ToEurAsync(m.Amount, m.Currency, moveDate, cancellationToken),
                    Currency = "EUR",
                    Kind = kind,
                    Description = string.IsNullOrEmpty(description) ? null : description[..Math.Min(200, description.Length)],
                    ExternalId = string.IsNullOrEmpty(extId) ? null : extId,
                    CreatedAt = DateTime.UtcNow,
                });
            }
            if (!dryRun && toAdd.Count > 0)
                await _investmentRepository.AddCashMovementsAsync(toAdd, cancellationToken);
        }
        catch (Exception ex) when (SchemaGuard.IsMissingSchema(ex))
        {
            result.CashMovementsImported = 0;
        }
    }

    public async Task<InvestmentDepositsDto> GetDepositsSummaryAsync(Guid householdId, Guid userId, CancellationToken cancellationToken = default)
    {
        var dto = new InvestmentDepositsDto();
        if (!await UserBelongsToHouseholdAsync(userId, householdId, cancellationToken)) return dto;

        var deposits = await _investmentRepository.GetDepositsByHouseholdIdAsync(householdId, cancellationToken);
        if (deposits.Count == 0) return dto;

        decimal total = 0m;
        foreach (var d in deposits)
        {
            // Quase sempre EUR (contas XTB em EUR). Outra moeda → converte pela taxa da data.
            if (string.Equals(d.Currency, "EUR", StringComparison.OrdinalIgnoreCase))
                total += d.Amount;
            else
                total += d.Amount * await _fxRateService.GetRateToEurAsync(d.Currency, d.Date, cancellationToken);
        }
        dto.TotalEur = total;
        dto.Count = deposits.Count;
        var holdings = await _investmentRepository.GetByHouseholdIdAsync(householdId, cancellationToken);
        var netDividends = (await SafeGetDividendsAsync(householdId, cancellationToken)).Sum(v => v.NetEur);
        var otherCash = (await SafeGetCashMovementsAsync(householdId, cancellationToken)).Sum(m => m.Amount);
        dto.UninvestedCashEur = BrokerCashMath.UninvestedCashEur(true, total, holdings.SelectMany(h => h.Transactions), netDividends, otherCash);
        dto.Items = deposits
            .OrderByDescending(d => d.Date).ThenByDescending(d => d.CreatedAt)
            .Select(d => new InvestmentDepositItemDto
            {
                Id = d.Id,
                Date = d.Date,
                Amount = d.Amount,
                Currency = d.Currency,
                Source = string.IsNullOrEmpty(d.ExternalId) ? "manual" : "import",
                AccountId = d.AccountId,
            }).ToList();
        return dto;
    }

    // Ajusta o saldo de uma conta do agregado (delta negativo = debita). Ignora se a conta não existe.
    private async Task ApplyAccountBalanceDeltaAsync(Guid? accountId, Guid householdId, decimal delta, CancellationToken cancellationToken)
    {
        if (accountId is not { } id || delta == 0m) return;
        var account = await _accountRepository.GetByIdAsync(id, cancellationToken);
        if (account == null || account.HouseholdId != householdId) return;
        account.Balance += delta;
        account.UpdatedAt = DateTime.UtcNow;
        await _accountRepository.UpdateAsync(account, cancellationToken);
    }

    public async Task<InvestmentDepositsDto> UpdateDepositAsync(Guid depositId, UpdateDepositRequest request, Guid householdId, Guid userId, CancellationToken cancellationToken = default)
    {
        if (!await UserBelongsToHouseholdAsync(userId, householdId, cancellationToken))
            return new InvestmentDepositsDto();
        var deposit = await _investmentRepository.GetDepositByIdAsync(depositId, cancellationToken);
        if (deposit == null || deposit.HouseholdId != householdId)
            return await GetDepositsSummaryAsync(householdId, userId, cancellationToken);

        // Reconcilia saldos: devolve o débito antigo, aplica o novo (lida com mudança de conta e de montante).
        await ApplyAccountBalanceDeltaAsync(deposit.AccountId, householdId, +deposit.Amount, cancellationToken);
        await ApplyAccountBalanceDeltaAsync(request.AccountId, householdId, -request.Amount, cancellationToken);

        var date = request.Date.Kind == DateTimeKind.Utc ? request.Date : DateTime.SpecifyKind(request.Date, DateTimeKind.Utc);
        deposit.Date = date.Date;
        deposit.Amount = request.Amount;
        deposit.AccountId = request.AccountId;
        deposit.UpdatedAt = DateTime.UtcNow;
        await _investmentRepository.UpdateDepositAsync(deposit, cancellationToken);

        return await GetDepositsSummaryAsync(householdId, userId, cancellationToken);
    }

    public async Task<InvestmentDepositsDto> DeleteDepositAsync(Guid depositId, Guid householdId, Guid userId, CancellationToken cancellationToken = default)
    {
        if (!await UserBelongsToHouseholdAsync(userId, householdId, cancellationToken))
            return new InvestmentDepositsDto();
        var deposit = await _investmentRepository.GetDepositByIdAsync(depositId, cancellationToken);
        if (deposit == null || deposit.HouseholdId != householdId)
            return await GetDepositsSummaryAsync(householdId, userId, cancellationToken);

        // Devolve ao saldo o que tinha sido debitado.
        await ApplyAccountBalanceDeltaAsync(deposit.AccountId, householdId, +deposit.Amount, cancellationToken);
        await _investmentRepository.DeleteDepositAsync(deposit, cancellationToken);

        return await GetDepositsSummaryAsync(householdId, userId, cancellationToken);
    }

    public async Task<InvestmentDepositsDto> AddManualDepositAsync(AddDepositRequest request, Guid householdId, Guid userId, CancellationToken cancellationToken = default)
    {
        if (!await UserBelongsToHouseholdAsync(userId, householdId, cancellationToken))
            return new InvestmentDepositsDto();

        var date = request.Date.Kind == DateTimeKind.Utc ? request.Date : DateTime.SpecifyKind(request.Date, DateTimeKind.Utc);

        // Débito opcional numa conta do agregado (o dinheiro que saiu para a corretora). Só regista a
        // conta se ela existir no agregado (para poder reconciliar depois em edições/eliminações).
        Guid? debitedAccountId = null;
        if (request.AccountId is { } accountId)
        {
            var account = await _accountRepository.GetByIdAsync(accountId, cancellationToken);
            if (account != null && account.HouseholdId == householdId)
            {
                account.Balance -= request.Amount;
                account.UpdatedAt = DateTime.UtcNow;
                await _accountRepository.UpdateAsync(account, cancellationToken);
                debitedAccountId = accountId;
            }
        }

        await _investmentRepository.AddDepositsAsync(new[]
        {
            new InvestmentDeposit
            {
                Id = Guid.NewGuid(),
                HouseholdId = householdId,
                Date = date.Date,
                Amount = request.Amount, // manual = sempre depósito (positivo)
                Currency = "EUR",
                ExternalId = null, // manual → sem dedup por ID
                AccountId = debitedAccountId,
                CreatedAt = DateTime.UtcNow,
            }
        }, cancellationToken);

        return await GetDepositsSummaryAsync(householdId, userId, cancellationToken);
    }

    /* ── Dividendos ── */

    public async Task<InvestmentDividendsDto> GetDividendsAsync(Guid householdId, Guid userId, CancellationToken cancellationToken = default)
    {
        var dto = new InvestmentDividendsDto();
        if (!await UserBelongsToHouseholdAsync(userId, householdId, cancellationToken)) return dto;

        var dividends = await SafeGetDividendsAsync(householdId, cancellationToken);
        foreach (var d in dividends.OrderByDescending(d => d.Date).ThenByDescending(d => d.CreatedAt))
        {
            var item = new InvestmentDividendItemDto
            {
                Id = d.Id,
                HoldingId = d.HoldingId,
                Symbol = d.Symbol,
                Date = d.Date,
                AmountGross = d.AmountGross,
                WithholdingTax = d.WithholdingTax,
                AmountNet = d.AmountNet,
                Currency = d.Currency,
                FxRateToEur = d.FxRateToEur,
                GrossEur = d.AmountGross * d.FxRateToEur,
                TaxEur = d.WithholdingTax * d.FxRateToEur,
                NetEur = d.NetEur,
                Source = string.IsNullOrEmpty(d.ExternalId) ? "manual" : "import",
            };
            dto.TotalGrossEur += item.GrossEur;
            dto.TotalTaxEur += item.TaxEur;
            dto.TotalNetEur += item.NetEur;
            dto.Items.Add(item);
        }
        dto.Count = dto.Items.Count;
        return dto;
    }

    public async Task<InvestmentDividendsDto?> AddDividendAsync(SaveDividendRequest request, Guid householdId, Guid userId, CancellationToken cancellationToken = default)
    {
        if (!await UserBelongsToHouseholdAsync(userId, householdId, cancellationToken)) return null;
        var holding = await _investmentRepository.GetByIdAsync(request.HoldingId, cancellationToken);
        if (holding == null || holding.HouseholdId != householdId) return null;

        var dividend = new InvestmentDividend
        {
            Id = Guid.NewGuid(),
            HouseholdId = householdId,
            ExternalId = null,
            CreatedAt = DateTime.UtcNow,
        };
        await ApplyDividendRequestAsync(dividend, request, holding, cancellationToken);
        await _investmentRepository.AddDividendsAsync(new[] { dividend }, cancellationToken);
        return await GetDividendsAsync(householdId, userId, cancellationToken);
    }

    public async Task<InvestmentDividendsDto?> UpdateDividendAsync(Guid dividendId, SaveDividendRequest request, Guid householdId, Guid userId, CancellationToken cancellationToken = default)
    {
        if (!await UserBelongsToHouseholdAsync(userId, householdId, cancellationToken)) return null;
        var dividend = await _investmentRepository.GetDividendByIdAsync(dividendId, cancellationToken);
        if (dividend == null || dividend.HouseholdId != householdId) return null;
        var holding = await _investmentRepository.GetByIdAsync(request.HoldingId, cancellationToken);
        if (holding == null || holding.HouseholdId != householdId) return null;

        await ApplyDividendRequestAsync(dividend, request, holding, cancellationToken);
        dividend.UpdatedAt = DateTime.UtcNow;
        await _investmentRepository.UpdateDividendAsync(dividend, cancellationToken);
        return await GetDividendsAsync(householdId, userId, cancellationToken);
    }

    public async Task<InvestmentDividendsDto?> DeleteDividendAsync(Guid dividendId, Guid householdId, Guid userId, CancellationToken cancellationToken = default)
    {
        if (!await UserBelongsToHouseholdAsync(userId, householdId, cancellationToken)) return null;
        var dividend = await _investmentRepository.GetDividendByIdAsync(dividendId, cancellationToken);
        if (dividend == null || dividend.HouseholdId != householdId) return null;
        await _investmentRepository.DeleteDividendAsync(dividend, cancellationToken);
        return await GetDividendsAsync(householdId, userId, cancellationToken);
    }

    private async Task ApplyDividendRequestAsync(InvestmentDividend dividend, SaveDividendRequest request, InvestmentHolding holding, CancellationToken cancellationToken)
    {
        var date = DateTime.SpecifyKind(ToUtc(request.Date).Date, DateTimeKind.Utc);
        var currency = string.IsNullOrWhiteSpace(request.Currency) ? holding.Currency : request.Currency.Trim().ToUpperInvariant();
        var tax = Math.Min(Math.Max(0m, request.WithholdingTax), request.AmountGross);
        dividend.HoldingId = holding.Id;
        dividend.Symbol = string.IsNullOrWhiteSpace(holding.ProviderSymbol) ? holding.Symbol : holding.ProviderSymbol;
        dividend.Date = date;
        dividend.AmountGross = request.AmountGross;
        dividend.WithholdingTax = tax;
        dividend.AmountNet = request.AmountGross - tax;
        dividend.Currency = currency;
        dividend.FxRateToEur = string.Equals(currency, "EUR", StringComparison.OrdinalIgnoreCase)
            ? 1m
            : await _fxRateService.GetRateToEurAsync(currency, date, cancellationToken);
    }

    /// <summary>
    /// Grava os dividendos do extrato (dedup por ExternalId), associados à posição pelo símbolo.
    /// Best-effort: se a tabela ainda não existir (migração por aplicar), ignora sem falhar a importação.
    /// </summary>
    private async Task ImportDividendsAsync(List<BrokerDividendDto> dividends, Guid householdId, bool dryRun, InvestmentImportResultDto result, CancellationToken cancellationToken)
    {
        try
        {
            var existingIds = new HashSet<string>(
                (await _investmentRepository.GetDividendsByHouseholdIdAsync(householdId, cancellationToken))
                    .Select(d => d.ExternalId).Where(id => !string.IsNullOrEmpty(id))!,
                StringComparer.Ordinal);

            var holdings = await _investmentRepository.GetByHouseholdIdAsync(householdId, cancellationToken);
            InvestmentHolding? Match(string symbol)
            {
                if (string.IsNullOrWhiteSpace(symbol)) return null;
                var bySymbol = holdings.FirstOrDefault(h => string.Equals(h.ProviderSymbol, symbol, StringComparison.OrdinalIgnoreCase));
                if (bySymbol != null) return bySymbol;
                var dot = symbol.IndexOf('.');
                var baseSym = dot > 0 ? symbol[..dot] : symbol;
                return holdings.FirstOrDefault(h => string.Equals(h.Symbol, baseSym, StringComparison.OrdinalIgnoreCase));
            }

            var toAdd = new List<InvestmentDividend>();
            foreach (var div in dividends)
            {
                var extId = div.ExternalId?.Trim() ?? string.Empty;
                if (div.AmountGross <= 0m) continue;
                var (currency, divisor) = MinorUnits.Normalize(div.Currency);
                var gross = div.AmountGross / divisor;
                if (!string.IsNullOrEmpty(extId) && !existingIds.Add(extId)) continue; // duplicado
                result.DividendsImported++;
                if (dryRun) continue;

                var date = ParseDateOnly(div.Date);
                var tax = Math.Min(Math.Max(0m, div.WithholdingTax / divisor), gross);
                var symbol = (div.ProviderSymbol ?? string.Empty).Trim();
                var holding = Match(symbol);
                toAdd.Add(new InvestmentDividend
                {
                    Id = Guid.NewGuid(),
                    HouseholdId = householdId,
                    HoldingId = holding?.Id,
                    Symbol = holding?.ProviderSymbol ?? symbol,
                    Date = date,
                    AmountGross = gross,
                    WithholdingTax = tax,
                    AmountNet = gross - tax,
                    Currency = currency,
                    FxRateToEur = currency == "EUR" ? 1m : await _fxRateService.GetRateToEurAsync(currency, date, cancellationToken),
                    ExternalId = string.IsNullOrEmpty(extId) ? null : extId,
                    CreatedAt = DateTime.UtcNow,
                });
            }
            if (!dryRun && toAdd.Count > 0)
                await _investmentRepository.AddDividendsAsync(toAdd, cancellationToken);
        }
        catch (Exception ex) when (SchemaGuard.IsMissingSchema(ex))
        {
            result.DividendsImported = 0; // migração AddInvestmentDividends por aplicar
        }
    }

    private static DateTime ParseDateOnly(string date)
    {
        if (DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d))
            return DateTime.SpecifyKind(d.Date, DateTimeKind.Utc);
        return DateTime.UtcNow.Date;
    }

    private readonly Dictionary<string, InstrumentSearchResult?> _isinResolveCache = new(StringComparer.OrdinalIgnoreCase);

    private static bool LooksLikeIsin(string s)
        => s.Length == 12 && char.IsLetter(s[0]) && char.IsLetter(s[1]) && char.IsDigit(s[11]);

    /// <summary>Resolve um ISIN → instrumento cotável (Twelve Data aceita ISIN). Best-effort, com cache por importação.</summary>
    private async Task<InstrumentSearchResult?> ResolveIsinAsync(string isin, string ticker, string currency, CancellationToken cancellationToken)
    {
        var cacheKey = $"{isin}|{ticker}|{currency}";
        if (_isinResolveCache.TryGetValue(cacheKey, out var cached)) return cached;
        InstrumentSearchResult? result = null;
        try
        {
            var results = await _marketDataProvider.SearchAsync(isin, cancellationToken);
            // O mesmo ISIN negoceia em várias bolsas: prefere a do ticker/moeda do extrato (com sufixo que o Yahoo cota).
            var sameCurrency = results.Where(r => string.Equals(r.Currency, currency, StringComparison.OrdinalIgnoreCase)
                && (r.ProviderSymbol.Contains('.') || r.Currency == "USD")).ToList();
            result = sameCurrency.FirstOrDefault(r => string.Equals(r.Symbol, ticker, StringComparison.OrdinalIgnoreCase))
                ?? sameCurrency.FirstOrDefault()
                ?? results.FirstOrDefault();
        }
        catch { /* rate-limit / falha → fica como ISIN */ }
        _isinResolveCache[cacheKey] = result;
        return result;
    }

    private async Task<InvestmentHolding> GetOrCreateHoldingForImportAsync(
        Dictionary<string, InvestmentHolding> cache, Guid householdId, BrokerTradeDto trade, CancellationToken cancellationToken)
    {
        if (cache.TryGetValue(trade.ProviderSymbol, out var cached)) return cached;

        // Sem ticker real (providerSymbol é um ISIN) → tenta resolver para um símbolo cotável + nome.
        var providerSymbol = trade.ProviderSymbol;
        var baseSymbol = trade.BaseSymbol;
        var name = string.IsNullOrWhiteSpace(trade.Name) ? trade.BaseSymbol : trade.Name;
        var exchange = trade.Exchange;
        var type = trade.Type;
        var isinForLookup = !string.IsNullOrWhiteSpace(trade.Isin) ? trade.Isin! : (LooksLikeIsin(providerSymbol) ? providerSymbol : null);

        // Ticker europeu sem bolsa (ex.: Trading 212 "VWCE" em EUR) → o Yahoo não o cota; o ISIN dá a bolsa.
        // Só para posições novas: quem já tem a posição com este símbolo mantém-na.
        var europeanWithoutExchange = isinForLookup != null && string.IsNullOrWhiteSpace(trade.Exchange)
            && !providerSymbol.Contains('.') && !providerSymbol.Contains('-')
            && !string.Equals(trade.Currency, "USD", StringComparison.OrdinalIgnoreCase)
            && await _investmentRepository.GetByProviderSymbolAsync(householdId, providerSymbol, cancellationToken) == null;

        if ((LooksLikeIsin(providerSymbol) || europeanWithoutExchange) && isinForLookup != null)
        {
            var r = await ResolveIsinAsync(isinForLookup, trade.BaseSymbol, trade.Currency, cancellationToken);
            if (r != null && !string.IsNullOrWhiteSpace(r.ProviderSymbol))
            {
                providerSymbol = r.ProviderSymbol;
                baseSymbol = string.IsNullOrWhiteSpace(r.Symbol) ? baseSymbol : r.Symbol;
                name = string.IsNullOrWhiteSpace(r.Name) ? name : r.Name;
                exchange = string.IsNullOrWhiteSpace(r.Exchange) ? exchange : r.Exchange;
                type = r.Type;
                // Moeda mantém-se a do extrato (o preço importado está nessa moeda); a conversão
                // do valor de mercado usa a moeda da cotação do Yahoo, por isso os totais em € batem certo.
            }
        }

        var holding = await _investmentRepository.GetByProviderSymbolAsync(householdId, providerSymbol, cancellationToken);
        if (holding == null)
        {
            holding = new InvestmentHolding
            {
                Id = Guid.NewGuid(),
                Symbol = baseSymbol,
                Exchange = exchange,
                ProviderSymbol = providerSymbol,
                Name = name,
                LogoDomain = null,
                Currency = string.IsNullOrWhiteSpace(trade.Currency) ? "EUR" : trade.Currency.ToUpperInvariant(),
                Type = type,
                HouseholdId = householdId,
                CreatedAt = DateTime.UtcNow,
            };
            await _investmentRepository.CreateAsync(holding, cancellationToken);
        }
        cache[trade.ProviderSymbol] = holding;
        return holding;
    }

    private async Task<InvestmentHoldingDto> BuildDtoAsync(InvestmentHolding holding, CancellationToken cancellationToken)
    {
        var quotes = await GetQuoteMapAsync(new[] { holding.ProviderSymbol }, cancellationToken);
        var rates = await _fxRateService.GetRatesToEurAsync(cancellationToken);
        var splits = await _marketDataProvider.GetSplitsAsync(holding.ProviderSymbol, cancellationToken);
        decimal dividendsEur = 0m;
        try
        {
            dividendsEur = (await _investmentRepository.GetDividendsByHoldingIdAsync(holding.Id, cancellationToken)).Sum(d => d.NetEur);
        }
        catch (Exception ex) when (SchemaGuard.IsMissingSchema(ex)) { /* migração por aplicar → sem dividendos */ }
        var fxFee = await SafeGetBrokerFxFeeAsync(holding.HouseholdId, cancellationToken);
        return ToDto(holding, quotes.GetValueOrDefault(holding.ProviderSymbol), rates, splits, fxFee, dividendsEur);
    }

    // A tabela HouseholdSettings chega com a migração AddHouseholdBrokerFxFee. Enquanto não existir, a taxa
    // conta como 0 (comportamento anterior) e só se volta a tentar passados alguns minutos (evita um erro por pedido).
    private static DateTime _settingsMissingUntilUtc = DateTime.MinValue;
    private static readonly TimeSpan SettingsRetryAfter = TimeSpan.FromMinutes(5);

    /// <summary>Taxa de conversão da corretora do agregado (%); 0 sem definição ou com a migração por aplicar.</summary>
    private async Task<decimal> SafeGetBrokerFxFeeAsync(Guid householdId, CancellationToken cancellationToken)
    {
        if (DateTime.UtcNow < _settingsMissingUntilUtc) return 0m;
        try
        {
            return await _investmentRepository.GetBrokerFxFeePercentAsync(householdId, cancellationToken);
        }
        catch (Exception ex) when (SchemaGuard.IsMissingSchema(ex))
        {
            _settingsMissingUntilUtc = DateTime.UtcNow + SettingsRetryAfter;
            return 0m;
        }
    }

    public const decimal MaxBrokerFxFeePercent = 5m;

    public async Task<InvestmentSettingsDto> GetSettingsAsync(Guid householdId, Guid userId, CancellationToken cancellationToken = default)
    {
        if (!await UserBelongsToHouseholdAsync(userId, householdId, cancellationToken)) return new InvestmentSettingsDto();
        return new InvestmentSettingsDto { BrokerFxFeePercent = await SafeGetBrokerFxFeeAsync(householdId, cancellationToken) };
    }

    public async Task<InvestmentSettingsDto?> SaveSettingsAsync(SaveInvestmentSettingsRequest request, Guid householdId, Guid userId, CancellationToken cancellationToken = default)
    {
        if (!await UserBelongsToHouseholdAsync(userId, householdId, cancellationToken))
            return null;
        if (request.BrokerFxFeePercent < 0m || request.BrokerFxFeePercent > MaxBrokerFxFeePercent)
            throw new ArgumentException("A taxa de conversão tem de estar entre 0% e 5%.");

        var percent = Math.Round(request.BrokerFxFeePercent, 4);
        await _investmentRepository.SetBrokerFxFeePercentAsync(householdId, percent, cancellationToken);
        _settingsMissingUntilUtc = DateTime.MinValue; // gravou → a tabela existe
        return new InvestmentSettingsDto { BrokerFxFeePercent = percent };
    }

    /// <summary>Dividendos do agregado; lista vazia se a tabela ainda não existe (migração por aplicar).</summary>
    /// <summary>Outros movimentos de caixa (juros, taxas, spinoffs); tabela em falta → nenhum.</summary>
    private async Task<IReadOnlyList<InvestmentCashMovement>> SafeGetCashMovementsAsync(Guid householdId, CancellationToken cancellationToken)
    {
        try
        {
            return await _investmentRepository.GetCashMovementsByHouseholdIdAsync(householdId, cancellationToken);
        }
        catch (Exception ex) when (SchemaGuard.IsMissingSchema(ex))
        {
            return Array.Empty<InvestmentCashMovement>();
        }
    }

    private async Task<IReadOnlyList<InvestmentDividend>> SafeGetDividendsAsync(Guid householdId, CancellationToken cancellationToken)
    {
        try
        {
            return await _investmentRepository.GetDividendsByHouseholdIdAsync(householdId, cancellationToken);
        }
        catch (Exception ex) when (SchemaGuard.IsMissingSchema(ex))
        {
            return Array.Empty<InvestmentDividend>();
        }
    }

    private static Dictionary<Guid, decimal> DividendsByHolding(IEnumerable<InvestmentDividend> dividends)
        => dividends.Where(d => d.HoldingId.HasValue)
            .GroupBy(d => d.HoldingId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(d => d.NetEur));

    private async Task<Dictionary<string, InstrumentQuote>> GetQuoteMapAsync(IEnumerable<string> symbols, CancellationToken cancellationToken)
    {
        var quotes = await _quoteRepository.GetBySymbolsAsync(symbols, cancellationToken);
        return quotes.ToDictionary(q => q.ProviderSymbol, InMajorUnits);
    }

    /// <summary>Cotações gravadas em pence (antes da conversão à entrada) → moeda principal.</summary>
    private static InstrumentQuote InMajorUnits(InstrumentQuote q)
    {
        var (currency, divisor) = MinorUnits.Normalize(q.Currency);
        if (divisor == 1m) return q;
        return new InstrumentQuote
        {
            Id = q.Id, ProviderSymbol = q.ProviderSymbol, Price = q.Price / divisor, Currency = currency, AsOf = q.AsOf,
            PreviousClose = q.PreviousClose / divisor, CreatedAt = q.CreatedAt, UpdatedAt = q.UpdatedAt,
        };
    }

    /// <summary>Dinheiro do extrato (depósitos, juros, taxas) em EUR ao câmbio da data: as somas dos fundos livres são em EUR.</summary>
    private async Task<decimal> ToEurAsync(decimal amount, string? currency, DateTime date, CancellationToken cancellationToken)
    {
        var (ccy, divisor) = MinorUnits.Normalize(currency);
        return ccy == "EUR" ? amount : amount / divisor * await _fxRateService.GetRateToEurAsync(ccy, date, cancellationToken);
    }

    private async Task<bool> UserBelongsToHouseholdAsync(Guid userId, Guid householdId, CancellationToken cancellationToken)
    {
        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        return user != null && user.HouseholdId.HasValue && user.HouseholdId.Value == householdId;
    }

    /// <summary>Busca os splits de vários símbolos em paralelo (deduplicados). Falhas → lista vazia.</summary>
    private async Task<Dictionary<string, IReadOnlyList<StockSplit>>> GetSplitsMapAsync(IEnumerable<string> symbols, CancellationToken cancellationToken)
    {
        var distinct = symbols.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var map = new Dictionary<string, IReadOnlyList<StockSplit>>(StringComparer.OrdinalIgnoreCase);
        if (distinct.Count == 0) return map;

        var tasks = distinct.ToDictionary(s => s, s => _marketDataProvider.GetSplitsAsync(s, cancellationToken), StringComparer.OrdinalIgnoreCase);
        await Task.WhenAll(tasks.Values);
        foreach (var kv in tasks) map[kv.Key] = kv.Value.Result;
        return map;
    }

    private static readonly IReadOnlyList<StockSplit> NoSplits = Array.Empty<StockSplit>();

    private static DateTime ToUtc(DateTime value)
        => value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static InvestmentHoldingDto ToDto(InvestmentHolding h, InstrumentQuote? quote, IReadOnlyDictionary<string, decimal> rates, IReadOnlyList<StockSplit> splits, decimal householdFxFeePercent, decimal dividendsEur = 0m)
    {
        decimal RateOf(string ccy) => rates.TryGetValue(ccy, out var r) ? r : 1m;

        // Ledger pelo custo médio ponderado (igual ao gráfico de evolução). Quantidades ajustadas a splits
        // (escala atual): os preços do Yahoo já vêm ajustados, por isso a quantidade tem de acompanhar.
        var ledger = PositionMath.Compute(h.Transactions, splits);
        var netQty = ledger.NetQuantity;
        var avgCost = ledger.AverageCostCcy; // na moeda do instrumento, para apresentação
        var investedEur = ledger.InvestedEur;

        decimal? currentPrice = quote?.Price;
        decimal? currentValueEur = null;
        decimal? returnEur = null;
        decimal? returnPct = null;
        decimal? dayChangeEur = null;
        decimal? dayChangePct = null;

        if (quote != null)
        {
            // Valor em EUR líquido da taxa de conversão da corretora (o que receberia ao vender), como a corretora mostra.
            var rate = RateOf(quote.Currency) * PositionMath.SellFxFeeFactor(h.Transactions, h.Currency, householdFxFeePercent);
            // Venda sem a compra registada (extrato incompleto) → quantidade negativa: vale 0, não uma dívida.
            var heldQty = Math.Max(0m, netQty);
            currentValueEur = heldQty * quote.Price * rate;
            returnEur = currentValueEur - investedEur;
            returnPct = investedEur != 0 ? returnEur / Math.Abs(investedEur) * 100m : null;

            if (PositionMath.DayChange(heldQty, quote.Price, quote.PreviousClose, rate) is { } day)
            {
                dayChangeEur = day.Eur;
                dayChangePct = day.Pct;
            }
        }

        // Retorno total = não realizado + realizado + dividendos. Posição aberta sem cotação → desconhecido.
        var isOpen = netQty > 0.000000001m;
        decimal? totalReturnEur = isOpen
            ? (returnEur is { } u ? u + ledger.RealizedGainEur + dividendsEur : null)
            : ledger.RealizedGainEur + dividendsEur;
        decimal? totalReturnPct = totalReturnEur is { } tr && ledger.TotalBuyCostEur > 0m
            ? tr / ledger.TotalBuyCostEur * 100m
            : null;

        return new InvestmentHoldingDto
        {
            Id = h.Id,
            HouseholdId = h.HouseholdId,
            Symbol = h.Symbol,
            Exchange = h.Exchange,
            ProviderSymbol = h.ProviderSymbol,
            Name = h.Name,
            Currency = h.Currency,
            Type = h.Type,
            LogoDomain = h.LogoDomain,
            Quantity = netQty,
            AverageCost = avgCost,
            CurrentPrice = currentPrice,
            PriceCurrency = quote?.Currency ?? h.Currency,
            PriceAsOf = quote?.AsOf,
            InvestedEur = investedEur,
            CurrentValueEur = currentValueEur,
            ReturnEur = returnEur,
            ReturnPct = returnPct,
            PreviousClose = quote?.PreviousClose,
            DayChangeEur = dayChangeEur,
            DayChangePct = dayChangePct,
            RealizedGainEur = ledger.RealizedGainEur,
            RealizedCostEur = ledger.RealizedCostEur,
            DividendsEur = dividendsEur,
            TotalReturnEur = totalReturnEur,
            TotalReturnPct = totalReturnPct,
            Transactions = h.Transactions
                .OrderByDescending(t => t.Date)
                .ThenByDescending(t => t.CreatedAt)
                .Select(t => new InvestmentTransactionDto
                {
                    Id = t.Id,
                    Operation = t.Operation,
                    Date = t.Date,
                    Quantity = t.Quantity,
                    UnitPrice = t.UnitPrice,
                    Commission = t.Commission,
                    FxFeePercent = t.FxFeePercent
                }).ToList()
        };
    }
}
