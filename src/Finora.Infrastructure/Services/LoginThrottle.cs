using System.Collections.Concurrent;

namespace Finora.Infrastructure.Services;

/// <summary>
/// Bloqueio de login por (conta, IP), em memória. Antes o bloqueio era só por conta (na BD): qualquer
/// pessoa que soubesse o email conseguia manter o dono sem entrar, falhando 5 vezes de 15 em 15 min.
/// Agora as falhas vindas de um IP só bloqueiam esse IP para essa conta — o dono, noutro IP, entra
/// normalmente (auditoria de segurança, dez/2026). O limite global de pedidos por IP continua a travar
/// ataques distribuídos de força bruta.
/// </summary>
public sealed class LoginThrottle
{
    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);
    private const int PruneThreshold = 10_000;

    public static LoginThrottle Shared { get; } = new();

    private sealed record Entry(int Failures, DateTime? LockedUntil, DateTime LastFailure);
    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    public static string Key(Guid userId, string? ip) => $"{userId:N}|{(string.IsNullOrWhiteSpace(ip) ? "unknown" : ip)}";

    /// <summary>Minutos (arredondados para cima) que faltam se esta conta+IP estiver bloqueada; senão null.</summary>
    public int? LockedMinutesRemaining(string key, DateTime nowUtc)
    {
        if (_entries.TryGetValue(key, out var e) && e.LockedUntil is { } until && until > nowUtc)
            return (int)Math.Ceiling((until - nowUtc).TotalMinutes);
        return null;
    }

    /// <summary>Regista uma falha. Devolve true se esta falha acabou de bloquear a conta+IP.</summary>
    public bool RegisterFailure(string key, DateTime nowUtc)
    {
        if (_entries.Count > PruneThreshold) Prune(nowUtc);

        var locked = false;
        _entries.AddOrUpdate(key,
            _ => new Entry(1, null, nowUtc),
            (_, e) =>
            {
                // Um bloqueio que já expirou recomeça a contagem.
                var failures = e.LockedUntil is { } u && u <= nowUtc ? 1 : e.Failures + 1;
                if (failures >= MaxFailedAttempts)
                {
                    locked = true;
                    return new Entry(0, nowUtc.Add(LockoutDuration), nowUtc);
                }
                return new Entry(failures, null, nowUtc);
            });
        return locked;
    }

    /// <summary>Login com sucesso a partir deste IP: limpa as falhas desse par.</summary>
    public void Reset(string key) => _entries.TryRemove(key, out _);

    /// <summary>Password redefinida: limpa as falhas da conta em todos os IPs.</summary>
    public void ResetUser(Guid userId)
    {
        var prefix = $"{userId:N}|";
        foreach (var k in _entries.Keys)
            if (k.StartsWith(prefix, StringComparison.Ordinal)) _entries.TryRemove(k, out _);
    }

    private void Prune(DateTime nowUtc)
    {
        foreach (var (k, e) in _entries)
        {
            var stale = (e.LockedUntil is { } u ? u : e.LastFailure.Add(LockoutDuration)) < nowUtc;
            if (stale) _entries.TryRemove(k, out _);
        }
    }
}
