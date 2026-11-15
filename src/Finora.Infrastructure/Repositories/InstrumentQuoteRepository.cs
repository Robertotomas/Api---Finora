using Finora.Application.Interfaces;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.Infrastructure.Repositories;

public class InstrumentQuoteRepository : IInstrumentQuoteRepository
{
    private readonly ApplicationDbContext _context;

    // A coluna PreviousClose chega com a migração AddInvestmentDividends. Enquanto não estiver aplicada,
    // lê/escreve sem ela (deteção na 1.ª falha, memorizada no processo) — as cotações continuam a funcionar.
    private static volatile bool _previousCloseMissing;

    public InstrumentQuoteRepository(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<IReadOnlyList<InstrumentQuote>> GetBySymbolsAsync(IEnumerable<string> providerSymbols, CancellationToken cancellationToken = default)
    {
        var symbols = providerSymbols.Distinct().ToList();
        if (symbols.Count == 0) return Array.Empty<InstrumentQuote>();

        if (!_previousCloseMissing)
        {
            try
            {
                return await _context.InstrumentQuotes
                    .AsNoTracking()
                    .Where(q => symbols.Contains(q.ProviderSymbol))
                    .ToListAsync(cancellationToken);
            }
            catch (Exception ex) when (SchemaGuard.IsMissingSchema(ex))
            {
                _previousCloseMissing = true;
            }
        }

        return await LegacyQuery(symbols).ToListAsync(cancellationToken);
    }

    /// <summary>Projeção sem a coluna PreviousClose (BD ainda sem a migração).</summary>
    private IQueryable<InstrumentQuote> LegacyQuery(List<string> symbols)
        => _context.InstrumentQuotes
            .AsNoTracking()
            .Where(q => symbols.Contains(q.ProviderSymbol))
            .Select(q => new InstrumentQuote
            {
                Id = q.Id,
                ProviderSymbol = q.ProviderSymbol,
                Price = q.Price,
                Currency = q.Currency,
                AsOf = q.AsOf,
                CreatedAt = q.CreatedAt,
                UpdatedAt = q.UpdatedAt,
            });

    public async Task UpsertAsync(IEnumerable<InstrumentQuote> quotes, CancellationToken cancellationToken = default)
    {
        var list = quotes.ToList();
        if (list.Count == 0) return;

        if (!_previousCloseMissing)
        {
            try
            {
                await UpsertTrackedAsync(list, cancellationToken);
                return;
            }
            catch (Exception ex) when (SchemaGuard.IsMissingSchema(ex))
            {
                _previousCloseMissing = true;
                _context.ChangeTracker.Clear();
            }
        }

        await UpsertLegacyAsync(list, cancellationToken);
    }

    private async Task UpsertTrackedAsync(List<InstrumentQuote> list, CancellationToken cancellationToken)
    {
        var symbols = list.Select(q => q.ProviderSymbol).Distinct().ToList();
        var existing = await _context.InstrumentQuotes
            .Where(q => symbols.Contains(q.ProviderSymbol))
            .ToDictionaryAsync(q => q.ProviderSymbol, cancellationToken);

        foreach (var q in list)
        {
            if (existing.TryGetValue(q.ProviderSymbol, out var current))
            {
                current.Price = q.Price;
                current.Currency = q.Currency;
                current.AsOf = q.AsOf;
                // Só substitui se veio um valor (não apaga o anterior por uma resposta incompleta).
                if (q.PreviousClose is > 0m) current.PreviousClose = q.PreviousClose;
                current.UpdatedAt = DateTime.UtcNow;
            }
            else
            {
                _context.InstrumentQuotes.Add(new InstrumentQuote
                {
                    Id = Guid.NewGuid(),
                    ProviderSymbol = q.ProviderSymbol,
                    Price = q.Price,
                    Currency = q.Currency,
                    AsOf = q.AsOf,
                    PreviousClose = q.PreviousClose,
                    CreatedAt = DateTime.UtcNow
                });
            }
        }

        await _context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Upsert sem tocar na coluna PreviousClose (BD ainda sem a migração).</summary>
    private async Task UpsertLegacyAsync(List<InstrumentQuote> list, CancellationToken cancellationToken)
    {
        var symbols = list.Select(q => q.ProviderSymbol).Distinct().ToList();
        var existingSymbols = (await LegacyQuery(symbols).Select(q => q.ProviderSymbol).ToListAsync(cancellationToken))
            .ToHashSet();

        foreach (var q in list)
        {
            var now = DateTime.UtcNow;
            if (existingSymbols.Contains(q.ProviderSymbol))
            {
                await _context.InstrumentQuotes
                    .Where(x => x.ProviderSymbol == q.ProviderSymbol)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(x => x.Price, q.Price)
                        .SetProperty(x => x.Currency, q.Currency)
                        .SetProperty(x => x.AsOf, q.AsOf)
                        .SetProperty(x => x.UpdatedAt, now), cancellationToken);
            }
            else
            {
                await _context.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO \"InstrumentQuotes\" (\"Id\", \"ProviderSymbol\", \"Price\", \"Currency\", \"AsOf\", \"CreatedAt\") VALUES ({Guid.NewGuid()}, {q.ProviderSymbol}, {q.Price}, {q.Currency}, {q.AsOf}, {now})",
                    cancellationToken);
                existingSymbols.Add(q.ProviderSymbol);
            }
        }
    }
}
