using System.Text.RegularExpressions;
using Finora.Domain.Enums;

namespace Finora.Infrastructure.Services.MarketData;

/// <summary>
/// Regras puras para completar o nome de uma posição a partir do nome completo do Yahoo.
/// Os extratos das corretoras (ex.: XTB) trazem nomes curtos ("AMD", "S&amp;P 500"); só se substituem
/// nomes "fracos" — nunca um nome que o utilizador escolheu na pesquisa ou escreveu.
/// </summary>
public static class InstrumentNaming
{
    // Formas jurídicas no fim do nome das empresas ("Apple Inc." → "Apple").
    private static readonly Regex LegalSuffix = new(
        @"[,\s]+(inc\.?|incorporated|corporation|corp\.?|co\.?|plc|n\.?v\.?|s\.?a\.?|ag|se|ltd\.?|limited)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex NonAlnum = new(@"[^a-z0-9]+", RegexOptions.Compiled);

    /// <summary>Nome de empresa sem a forma jurídica final (aplicado repetidamente: "X Holdings, Inc." → "X Holdings").</summary>
    public static string CleanCompanyName(string name)
    {
        var n = name.Trim();
        string prev;
        do
        {
            prev = n;
            n = LegalSuffix.Replace(n, "").Trim().TrimEnd(',').Trim();
        } while (n != prev && n.Length > 0);
        return n.Length > 0 ? n : name.Trim();
    }

    /// <summary>
    /// Nome a gravar, ou null se o atual deve ficar. Substitui quando o nome atual é só o ticker
    /// (ex.: "AMD"), e — nos ETFs/fundos — também quando é uma abreviatura contida no nome completo
    /// ("S&amp;P 500" ⊂ "Vanguard S&amp;P 500 UCITS ETF…"). Ações ficam sem a forma jurídica.
    /// </summary>
    public static string? ImprovedName(string? currentName, string symbol, string providerSymbol, InstrumentType type, string? longName)
    {
        if (string.IsNullOrWhiteSpace(longName)) return null;

        var candidate = type == InstrumentType.Stock ? CleanCompanyName(longName) : longName.Trim();
        if (candidate.Length > 200) candidate = candidate[..200];

        var current = (currentName ?? "").Trim();
        if (string.Equals(current, candidate, StringComparison.OrdinalIgnoreCase)) return null;

        var isTicker = current.Length == 0
            || string.Equals(current, symbol, StringComparison.OrdinalIgnoreCase)
            || string.Equals(current, providerSymbol, StringComparison.OrdinalIgnoreCase)
            || string.Equals(current, YahooSymbolMap.StripExchangeSuffix(providerSymbol), StringComparison.OrdinalIgnoreCase);
        if (isTicker) return candidate;

        if (type != InstrumentType.Stock)
        {
            var c = Normalize(current);
            var full = Normalize(candidate);
            if (c.Length > 0 && full.Length > c.Length && full.Contains(c, StringComparison.Ordinal)) return candidate;
        }
        return null;
    }

    private static string Normalize(string s) => NonAlnum.Replace(s.ToLowerInvariant(), " ").Trim();
}
