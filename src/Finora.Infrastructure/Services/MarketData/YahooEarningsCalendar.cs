using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Finora.Application.Interfaces;
using Microsoft.Extensions.Logging;

namespace Finora.Infrastructure.Services.MarketData;

/// <summary>
/// Datas de resultados via Yahoo (não-oficial, sem chave). Ao contrário das cotações, este endereço exige uma
/// sessão: um cookie e um código ("crumb"), partilhados por todos os pedidos e renovados quando expiram.
/// Se o Yahoo falhar, o Calendário fica só sem estes eventos.
/// </summary>
public class YahooEarningsCalendar(HttpClient http, ILogger<YahooEarningsCalendar> logger) : IEarningsCalendar
{
    private static readonly TimeSpan Ttl = TimeSpan.FromHours(12);
    /// <summary>Depois de uma falha, espera antes de voltar a tentar (não insistir com o Yahoo).</summary>
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(10);

    private sealed record Session(string Cookie, string Crumb);

    private static readonly ConcurrentDictionary<string, (DateTime ExpiresAt, EarningsDate? Value)> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim SessionLock = new(1, 1);
    private static Session? _session;
    private static DateTime _noSessionUntil;

    public async Task<IReadOnlyDictionary<string, EarningsDate>> GetNextAsync(IEnumerable<string> providerSymbols, CancellationToken ct = default)
    {
        var symbols = providerSymbols.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        using var gate = new SemaphoreSlim(4);
        var found = await Task.WhenAll(symbols.Select(async symbol =>
        {
            await gate.WaitAsync(ct);
            try { return (symbol, value: await GetOneAsync(symbol, ct)); }
            finally { gate.Release(); }
        }));
        return found.Where(f => f.value != null).ToDictionary(f => f.symbol, f => f.value!, StringComparer.OrdinalIgnoreCase);
    }

    private async Task<EarningsDate?> GetOneAsync(string symbol, CancellationToken ct)
    {
        if (Cache.TryGetValue(symbol, out var hit) && hit.ExpiresAt > DateTime.UtcNow) return hit.Value;
        try
        {
            // A segunda tentativa é para quando a sessão expirou.
            for (var attempt = 0; attempt < 2; attempt++)
            {
                if (await GetSessionAsync(ct) is not { } session) return hit.Value;

                using var request = new HttpRequestMessage(HttpMethod.Get,
                    $"https://query2.finance.yahoo.com/v10/finance/quoteSummary/{Uri.EscapeDataString(symbol)}?modules=calendarEvents&crumb={Uri.EscapeDataString(session.Crumb)}");
                request.Headers.TryAddWithoutValidation("Cookie", session.Cookie);
                using var response = await http.SendAsync(request, ct);

                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    Interlocked.CompareExchange(ref _session, null, session);
                    continue;
                }
                // 404 = sem dados desta empresa (ETFs): é uma resposta, não uma falha.
                if (response.StatusCode != HttpStatusCode.NotFound) response.EnsureSuccessStatusCode();
                var value = response.IsSuccessStatusCode ? Parse(await response.Content.ReadAsStringAsync(ct)) : null;
                Cache[symbol] = (DateTime.UtcNow + Ttl, value);
                return value;
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Earnings date failed for '{Symbol}'", symbol);
        }
        Cache[symbol] = (DateTime.UtcNow + RetryAfterFailure, hit.Value);
        return hit.Value;
    }

    private async Task<Session?> GetSessionAsync(CancellationToken ct)
    {
        if (_session is { } current) return current;
        await SessionLock.WaitAsync(ct);
        try
        {
            if (_session is { } ready) return ready;
            if (DateTime.UtcNow < _noSessionUntil) return null;
            _noSessionUntil = DateTime.UtcNow + RetryAfterFailure;

            // Esta página responde 404, mas é ela que entrega o cookie.
            using var first = await http.GetAsync("https://fc.yahoo.com/", ct);
            if (!first.Headers.TryGetValues("Set-Cookie", out var cookies)) return null;
            var cookie = string.Join("; ", cookies.Select(c => c.Split(';')[0]));

            using var request = new HttpRequestMessage(HttpMethod.Get, "https://query2.finance.yahoo.com/v1/test/getcrumb");
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
            using var response = await http.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            var crumb = (await response.Content.ReadAsStringAsync(ct)).Trim();
            if (crumb.Length is 0 or > 50) return null; // página de erro em vez do código

            _noSessionUntil = default;
            return _session = new Session(cookie, crumb);
        }
        finally { SessionLock.Release(); }
    }

    /// <summary>Lê a próxima data de resultados. Null se a resposta não a tiver.</summary>
    public static EarningsDate? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("quoteSummary", out var summary)
            || !summary.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Array || result.GetArrayLength() == 0
            || !result[0].TryGetProperty("calendarEvents", out var events)
            || !events.TryGetProperty("earnings", out var earnings)
            || !earnings.TryGetProperty("earningsDate", out var dates) || dates.ValueKind != JsonValueKind.Array || dates.GetArrayLength() == 0
            || !dates[0].TryGetProperty("raw", out var raw) || !raw.TryGetInt64(out var seconds))
            return null;

        // Com duas datas, o Yahoo está a dar um intervalo: também é uma estimativa.
        var estimated = dates.GetArrayLength() > 1
            || (earnings.TryGetProperty("isEarningsDateEstimate", out var flag) && flag.ValueKind == JsonValueKind.True);
        return new EarningsDate(DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime), estimated);
    }
}
