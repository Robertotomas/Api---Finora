using Finora.Application.Interfaces;
using Finora.Domain.Entities;
using Finora.Infrastructure.Services.MarketData;
using Microsoft.Extensions.Logging;

namespace Finora.Infrastructure.Services;

public class MarketDataRefreshService : IMarketDataRefreshService
{
    private readonly IInvestmentRepository _investmentRepository;
    private readonly IInstrumentQuoteRepository _quoteRepository;
    private readonly IMarketDataProvider _provider;
    private readonly ILogger<MarketDataRefreshService> _logger;

    public MarketDataRefreshService(
        IInvestmentRepository investmentRepository,
        IInstrumentQuoteRepository quoteRepository,
        IMarketDataProvider provider,
        ILogger<MarketDataRefreshService> logger)
    {
        _investmentRepository = investmentRepository;
        _quoteRepository = quoteRepository;
        _provider = provider;
        _logger = logger;
    }

    // Cooldown GLOBAL por símbolo: fora do job diário, só se vai ao Yahoo buscar cotações "velhas"
    // (ou em falta). Como as quotes estão em BD partilhadas por símbolo entre agregados, isto limita o
    // total de chamadas externas independentemente de quantos users carreguem em "Atualizar".
    private static readonly TimeSpan QuoteFreshness = TimeSpan.FromMinutes(10);

    public async Task<int> RefreshAllAsync(CancellationToken cancellationToken = default)
    {
        var symbols = await _investmentRepository.GetDistinctProviderSymbolsAsync(cancellationToken);
        return await RefreshSymbolsAsync(symbols, cancellationToken, force: true);
    }

    public async Task<int> RefreshSymbolsAsync(IEnumerable<string> providerSymbols, CancellationToken cancellationToken = default, bool force = false)
    {
        var symbols = providerSymbols.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList();
        if (symbols.Count == 0) return 0;

        if (!force)
        {
            // Filtra os símbolos cuja cotação ainda está fresca (atualizada há < QuoteFreshness): esses
            // saem da BD, sem nova chamada externa. Só os velhos/em falta vão ao Yahoo.
            var existing = await _quoteRepository.GetBySymbolsAsync(symbols, cancellationToken);
            var cutoff = DateTime.UtcNow - QuoteFreshness;
            var fresh = existing
                .Where(q => (q.UpdatedAt ?? q.CreatedAt) >= cutoff)
                .Select(q => q.ProviderSymbol)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            symbols = symbols.Where(s => !fresh.Contains(s)).ToList();
            if (symbols.Count == 0) return 0; // tudo fresco → zero chamadas externas
        }

        var quotes = await _provider.GetQuotesAsync(symbols, cancellationToken);
        if (quotes.Count == 0) return 0;

        await _quoteRepository.UpsertAsync(quotes.Select(q => new InstrumentQuote
        {
            ProviderSymbol = q.ProviderSymbol,
            Price = q.Price,
            Currency = q.Currency,
            AsOf = q.AsOf,
            PreviousClose = q.PreviousClose
        }), cancellationToken);

        // Best-effort: completar nomes curtos e o domínio do logo. Nunca falha o refresh.
        try { await EnrichHoldingsAsync(quotes, cancellationToken); }
        catch (Exception ex) { _logger.LogWarning(ex, "Enriquecimento de nomes/logos das posições falhou"); }

        return quotes.Count;
    }

    /// <summary>
    /// Completa o nome das posições com o nome completo do fornecedor quando o atual é só o ticker ou
    /// uma abreviatura (regras em <see cref="InstrumentNaming"/>).
    /// </summary>
    private async Task EnrichHoldingsAsync(IReadOnlyList<MarketQuote> quotes, CancellationToken cancellationToken)
    {
        var bySymbol = quotes
            .Where(q => !string.IsNullOrWhiteSpace(q.LongName))
            .GroupBy(q => q.ProviderSymbol, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().LongName!, StringComparer.OrdinalIgnoreCase);
        if (bySymbol.Count == 0) return;

        var holdings = await _investmentRepository.GetTrackedByProviderSymbolsAsync(bySymbol.Keys, cancellationToken);
        if (holdings.Count == 0) return;

        var changed = false;
        foreach (var h in holdings)
        {
            if (!bySymbol.TryGetValue(h.ProviderSymbol, out var longName)) continue;
            var better = InstrumentNaming.ImprovedName(h.Name, h.Symbol, h.ProviderSymbol, h.Type, longName);
            if (better != null) { h.Name = better; changed = true; }
        }

        // O LogoDomain NÃO é preenchido aqui de propósito: a pesquisa por nome do Logo.dev erra muito
        // (testado nov/2026: "Advanced Micro Devices" → mdimembrane.com, "Sony Group" → sonygroup.in) e o
        // domínio tem prioridade sobre o logo por ticker no frontend, que já acerta nas ações cotadas.

        if (changed) await _investmentRepository.SaveChangesAsync(cancellationToken);
    }
}
