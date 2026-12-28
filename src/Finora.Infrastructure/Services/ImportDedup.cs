using System.Text.RegularExpressions;

namespace Finora.Infrastructure.Services;

/// <summary>
/// Deduplicação de negócios importados. O importador genérico grava <c>imp{hash do cabeçalho}:{id}</c>;
/// se a corretora mudar uma coluna, o hash muda e o mesmo negócio pareceria novo. Por isso compara-se
/// também o identificador sem o prefixo do perfil. Os ids gravados NÃO mudam. Lógica pura, testável.
/// </summary>
public sealed class ImportDedup
{
    /// <summary>Ids mais curtos ("1", "42") podem repetir-se entre corretoras: só contam com o prefixo.</summary>
    internal const int MinDistinctiveLength = 8;

    private static readonly Regex ProfilePrefix = new("^imp[0-9a-z]{1,7}:", RegexOptions.CultureInvariant);

    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);

    public ImportDedup(IEnumerable<string?> existingIds)
    {
        foreach (var id in existingIds)
            if (!string.IsNullOrEmpty(id)) _seen.Add(CanonicalKey(id));
    }

    /// <summary>Regista o id; false se já existia (duplicado). Sem id → nunca é duplicado.</summary>
    public bool TryAdd(string? externalId)
        => string.IsNullOrEmpty(externalId) || _seen.Add(CanonicalKey(externalId));

    /// <summary>Chave de comparação: sem o prefixo do perfil, quando o resto é suficientemente distintivo.</summary>
    public static string CanonicalKey(string externalId)
    {
        var m = ProfilePrefix.Match(externalId);
        if (!m.Success) return externalId;
        var rest = externalId[m.Length..];
        return rest.Length >= MinDistinctiveLength ? "imp:" + rest : externalId;
    }
}
