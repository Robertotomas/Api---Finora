using System.Text;
using Finora.Application.Options;
using Finora.Domain.Entities;
using Finora.Infrastructure.Services;
using Microsoft.Extensions.Options;

namespace Finora.Domain.Tests;

public class AdminAccessTests
{
    private const string Secret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ"; // "12345678901234567890" (RFC 6238)
    private static readonly DateTime Now = new(2027, 1, 5, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Owner = Guid.NewGuid();

    private static AdminAccess Create(string email = "dono@exemplo.pt", string secret = Secret) =>
        new(Options.Create(new AdminOptions { Email = email, TotpSecret = secret }));

    private static string CodeAt(DateTime t) => Totp.Code(Totp.DecodeSecret(Secret)!, Totp.StepAt(t));

    private static User Account(string email = "dono@exemplo.pt", bool confirmed = true) =>
        new() { Id = Owner, Email = email, EmailConfirmed = confirmed };

    [Theory] // vetores do RFC 6238 (últimos 6 dígitos)
    [InlineData(59, "287082")]
    [InlineData(1111111109, "081804")]
    [InlineData(20000000000, "353130")]
    public void Totp_MatchesTheRfc(long unix, string expected) =>
        Assert.Equal(expected, Totp.Code(Encoding.ASCII.GetBytes("12345678901234567890"), unix / 30));

    [Fact]
    public void OnlyTheConfiguredConfirmedAccountIsAdmin()
    {
        var access = Create();
        Assert.True(access.IsAdmin(Account("Dono@Exemplo.pt")));
        Assert.False(access.IsAdmin(Account("outro@exemplo.pt")));
        Assert.False(access.IsAdmin(Account(confirmed: false)));
        Assert.False(access.IsAdmin(null));
    }

    [Theory]
    [InlineData("", Secret)]
    [InlineData("dono@exemplo.pt", "")]
    [InlineData("dono@exemplo.pt", "GEZDGNBV")]   // curto demais
    [InlineData("dono@exemplo.pt", "não é base32!")]
    public void IncompleteConfiguration_ClosesTheDoor(string email, string secret)
    {
        var access = Create(email, secret);
        Assert.False(access.IsAdmin(Account(email)));
        Assert.Equal(AdminCodeResult.Invalid, access.Verify(Owner, CodeAt(Now), Now, out var token));
        Assert.Null(token);
    }

    [Fact]
    public void WithoutCode_OnlyTheConfiguredAccountIsAdmin()
    {
        static AdminAccess NoCode(string email) => new(Options.Create(new AdminOptions { Email = email, RequireCode = false }));
        Assert.True(NoCode("dono@exemplo.pt").IsAdmin(Account()));
        Assert.False(NoCode("dono@exemplo.pt").IsAdmin(Account("outro@exemplo.pt")));
        Assert.False(NoCode("dono@exemplo.pt").IsAdmin(Account(confirmed: false)));
        Assert.False(NoCode("").IsAdmin(Account("")));
        Assert.True(Create().RequiresCode); // ligado por defeito
    }

    [Fact]
    public void ACodeWorksOnlyOnce()
    {
        var access = Create();
        Assert.Equal(AdminCodeResult.Ok, access.Verify(Owner, CodeAt(Now), Now, out _));
        Assert.Equal(AdminCodeResult.Invalid, access.Verify(Owner, CodeAt(Now), Now, out _));
    }

    [Fact]
    public void FiveWrongCodes_Lock_EvenForTheRightCode()
    {
        var access = Create();
        for (var i = 0; i < 4; i++) Assert.Equal(AdminCodeResult.Invalid, access.Verify(Owner, "x", Now, out _));
        Assert.Equal(AdminCodeResult.JustLocked, access.Verify(Owner, null, Now, out _));
        Assert.Equal(AdminCodeResult.Locked, access.Verify(Owner, CodeAt(Now), Now, out _));
        var later = Now.Add(AdminAccess.Lockout);
        Assert.Equal(AdminCodeResult.Ok, access.Verify(Owner, CodeAt(later), later, out _));
    }

    [Fact]
    public void Session_BelongsToTheUser_AndExpires()
    {
        var access = Create();
        access.Verify(Owner, CodeAt(Now), Now, out var token);
        Assert.True(access.ValidateSession(Owner, token, Now));
        Assert.False(access.ValidateSession(Guid.NewGuid(), token, Now));
        Assert.False(access.ValidateSession(Owner, token + "0", Now));
        Assert.False(access.ValidateSession(Owner, null, Now));
        Assert.False(access.ValidateSession(Owner, token, Now.Add(AdminAccess.IdleTimeout).AddSeconds(1)));
        Assert.False(access.ValidateSession(Owner, token, Now)); // expirada não volta
    }

    [Fact]
    public void AutomaticRequests_DoNotKeepTheSessionAlive()
    {
        var access = Create();
        access.Verify(Owner, CodeAt(Now), Now, out var token);
        Assert.True(access.ValidateSession(Owner, token, Now.AddMinutes(20), renew: false));
        Assert.False(access.ValidateSession(Owner, token, Now.AddMinutes(31), renew: false));
    }

    [Fact]
    public void Session_HasAMaximumDuration_AndCanBeClosed()
    {
        var access = Create();
        access.Verify(Owner, CodeAt(Now), Now, out var token);
        var t = Now;
        for (; t <= Now.Add(AdminAccess.MaxDuration); t = t.AddMinutes(20)) Assert.True(access.ValidateSession(Owner, token, t));
        Assert.False(access.ValidateSession(Owner, token, t));

        access.Verify(Owner, CodeAt(t), t, out token);
        access.EndSession();
        Assert.False(access.ValidateSession(Owner, token, t));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("/goals", true)]
    [InlineData("https://finoraflow.com/x", true)]
    [InlineData("//mau.com", false)]
    [InlineData("/\\mau.com", false)]
    [InlineData("http://mau.com", false)]
    [InlineData("javascript:alert(1)", false)]
    public void AnnouncementLinks(string? url, bool allowed) => Assert.Equal(allowed, AnnouncementService.IsAllowedLink(url));

    [Fact]
    public void Images_AreRecognisedByContent()
    {
        Assert.Equal("image/jpeg", ImageUpload.ContentType([0xFF, 0xD8, 0xFF, 0xE0]));
        Assert.Null(ImageUpload.ContentType("<svg onload=alert(1)>"u8));
        Assert.Null(ImageUpload.ContentType([]));
    }
}
