namespace Finora.Infrastructure.Services;

/// <summary>
/// Moedas cotadas em subunidades (Londres em pence, Joanesburgo em cêntimos, Telavive em agorot).
/// Tudo é convertido para a moeda principal à entrada: "GBp" 8500 → GBP 85. Lógica pura, testável.
/// </summary>
public static class MinorUnits
{
    /// <summary>Moeda principal e divisor a aplicar ao preço. "GBp" (pence) ≠ "GBP" (libras): a caixa conta.</summary>
    public static (string Currency, decimal Divisor) Normalize(string? currency)
    {
        var c = (currency ?? string.Empty).Trim();
        if (c.Length == 0) return ("EUR", 1m);
        if (c == "GBp" || c.Equals("GBX", StringComparison.OrdinalIgnoreCase)) return ("GBP", 100m);
        if (c == "ZAc" || c.Equals("ZAX", StringComparison.OrdinalIgnoreCase)) return ("ZAR", 100m);
        if (c.Equals("ILA", StringComparison.OrdinalIgnoreCase)) return ("ILS", 100m);
        return (c.ToUpperInvariant(), 1m);
    }
}
