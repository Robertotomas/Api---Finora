using System.Security.Cryptography;
using System.Text;
using Finora.Application.Options;
using Finora.Domain.Entities;
using Microsoft.Extensions.Options;

namespace Finora.Infrastructure.Services;

public enum AdminCodeResult { Ok, Invalid, Locked, JustLocked }

/// <summary>
/// Segunda barreira do /admin: além da sessão da conta certa, exige um código da app de autenticação e só então
/// emite uma sessão de administração curta. Assim, uma palavra-passe ou um token roubados não chegam para entrar.
/// Singleton em memória de propósito: reiniciar o servidor fecha as sessões de administração.
/// </summary>
public sealed class AdminAccess(IOptions<AdminOptions> options)
{
    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan Lockout = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan MaxDuration = TimeSpan.FromHours(8);
    private const int MinSecretBytes = 16;

    private readonly string _email = options.Value.Email.Trim();
    private readonly byte[]? _secret = Totp.DecodeSecret(options.Value.TotpSecret);
    private readonly Lock _gate = new();

    // Só existe uma conta de administração, por isso um estado único chega.
    private int _failures;
    private DateTime _lockedUntil;
    private long _lastUsedStep;
    private (byte[] Hash, Guid UserId, DateTime StartedAt, DateTime LastUsedAt)? _session;

    public string Email => _email;

    public bool RequiresCode => options.Value.RequireCode;

    private bool HasStrongSecret => _secret is { Length: >= MinSecretBytes };

    /// <summary>Sem email, ou com o código ligado e um segredo em falta/fraco, ninguém é administrador.</summary>
    public bool IsConfigured => _email.Length > 0 && (!RequiresCode || HasStrongSecret);

    /// <summary>O utilizador tem de vir da BD (não dos claims do token) e ter o email confirmado.</summary>
    public bool IsAdmin(User? user) =>
        IsConfigured && user is { EmailConfirmed: true }
        && string.Equals(user.Email.Trim(), _email, StringComparison.OrdinalIgnoreCase);

    public AdminCodeResult Verify(Guid userId, string? code, DateTime nowUtc, out string? token)
    {
        token = null;
        if (!IsConfigured || !HasStrongSecret) return AdminCodeResult.Invalid;

        lock (_gate)
        {
            if (nowUtc < _lockedUntil) return AdminCodeResult.Locked;

            var given = Encoding.UTF8.GetBytes(code?.Trim() ?? string.Empty);
            var current = Totp.StepAt(nowUtc);
            // ±30 s de tolerância para relógios desacertados; um código já usado não serve outra vez.
            for (var step = current - 1; step <= current + 1; step++)
            {
                if (step <= _lastUsedStep) continue;
                if (!CryptographicOperations.FixedTimeEquals(given, Encoding.UTF8.GetBytes(Totp.Code(_secret!, step)))) continue;

                _lastUsedStep = step;
                _failures = 0;
                token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                _session = (Hash(token), userId, nowUtc, nowUtc);
                return AdminCodeResult.Ok;
            }

            if (++_failures < MaxFailedAttempts) return AdminCodeResult.Invalid;
            _failures = 0;
            _lockedUntil = nowUtc.Add(Lockout);
            return AdminCodeResult.JustLocked;
        }
    }

    /// <summary>Valida a sessão de administração (30 min sem uso ou 8 h no total terminam-na) e, com <paramref name="renew"/>, conta como uso.</summary>
    public bool ValidateSession(Guid userId, string? token, DateTime nowUtc, bool renew = true)
    {
        if (string.IsNullOrEmpty(token)) return false;
        lock (_gate)
        {
            if (_session is not { } s || s.UserId != userId) return false;
            if (!CryptographicOperations.FixedTimeEquals(Hash(token), s.Hash)) return false;
            if (nowUtc - s.LastUsedAt > IdleTimeout || nowUtc - s.StartedAt > MaxDuration)
            {
                _session = null;
                return false;
            }
            if (renew) _session = s with { LastUsedAt = nowUtc };
            return true;
        }
    }

    public void EndSession()
    {
        lock (_gate) _session = null;
    }

    private static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
