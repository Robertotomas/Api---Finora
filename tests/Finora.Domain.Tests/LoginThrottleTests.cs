using Finora.Infrastructure.Services;
using Xunit;

namespace Finora.Domain.Tests;

/// <summary>Bloqueio de login por (conta, IP): falhas de um IP não podem bloquear o dono noutro IP.</summary>
public class LoginThrottleTests
{
    private static readonly DateTime T0 = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void CincoFalhas_BloqueiamSoEsseIp()
    {
        var t = new LoginThrottle();
        var user = Guid.NewGuid();
        var attacker = LoginThrottle.Key(user, "1.1.1.1");
        var owner = LoginThrottle.Key(user, "2.2.2.2");

        for (var i = 1; i < LoginThrottle.MaxFailedAttempts; i++)
            Assert.False(t.RegisterFailure(attacker, T0));
        Assert.True(t.RegisterFailure(attacker, T0));

        Assert.Equal(15, t.LockedMinutesRemaining(attacker, T0));
        Assert.Null(t.LockedMinutesRemaining(owner, T0));
    }

    [Fact]
    public void BloqueioExpira_ERecomecaAContagem()
    {
        var t = new LoginThrottle();
        var key = LoginThrottle.Key(Guid.NewGuid(), "1.1.1.1");
        for (var i = 0; i < LoginThrottle.MaxFailedAttempts; i++) t.RegisterFailure(key, T0);

        var after = T0.Add(LoginThrottle.LockoutDuration).AddSeconds(1);
        Assert.Null(t.LockedMinutesRemaining(key, after));
        Assert.False(t.RegisterFailure(key, after)); // primeira falha de uma nova contagem
    }

    [Fact]
    public void Sucesso_LimpaAsFalhasDoPar()
    {
        var t = new LoginThrottle();
        var key = LoginThrottle.Key(Guid.NewGuid(), "1.1.1.1");
        for (var i = 1; i < LoginThrottle.MaxFailedAttempts; i++) t.RegisterFailure(key, T0);
        t.Reset(key);
        Assert.False(t.RegisterFailure(key, T0)); // volta a 1
    }

    [Fact]
    public void ResetUser_DesbloqueiaTodosOsIpsDaConta()
    {
        var t = new LoginThrottle();
        var user = Guid.NewGuid();
        var other = LoginThrottle.Key(Guid.NewGuid(), "9.9.9.9");
        foreach (var ip in new[] { "1.1.1.1", "2.2.2.2" })
            for (var i = 0; i < LoginThrottle.MaxFailedAttempts; i++) t.RegisterFailure(LoginThrottle.Key(user, ip), T0);
        for (var i = 0; i < LoginThrottle.MaxFailedAttempts; i++) t.RegisterFailure(other, T0);

        t.ResetUser(user);

        Assert.Null(t.LockedMinutesRemaining(LoginThrottle.Key(user, "1.1.1.1"), T0));
        Assert.Null(t.LockedMinutesRemaining(LoginThrottle.Key(user, "2.2.2.2"), T0));
        Assert.NotNull(t.LockedMinutesRemaining(other, T0)); // outra conta não é afetada
    }
}
