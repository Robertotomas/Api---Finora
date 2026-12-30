using Finora.Infrastructure.Services;

namespace Finora.Domain.Tests;

public class TaxDateTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("  ", true)]
    [InlineData("https://info.portaldasfinancas.gov.pt/x", true)]
    [InlineData("http://exemplo.pt", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("//exemplo.pt", false)]
    [InlineData("/goals", false)]
    public void SourceMustBeHttps(string? url, bool allowed) => Assert.Equal(allowed, TaxDateService.IsAllowedSource(url));
}
