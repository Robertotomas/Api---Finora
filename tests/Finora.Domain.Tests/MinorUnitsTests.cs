using Finora.Infrastructure.Services;
using Xunit;

namespace Finora.Domain.Tests;

public class MinorUnitsTests
{
    [Theory]
    [InlineData("GBp", "GBP", 100)]
    [InlineData("GBX", "GBP", 100)]
    [InlineData("gbx", "GBP", 100)]
    [InlineData("GBP", "GBP", 1)] // libras não são pence
    [InlineData("ZAc", "ZAR", 100)]
    [InlineData("ILA", "ILS", 100)]
    [InlineData("usd", "USD", 1)]
    [InlineData("", "EUR", 1)]
    [InlineData(null, "EUR", 1)]
    public void Normalize_ConverteSubunidades(string? input, string currency, int divisor)
        => Assert.Equal((currency, (decimal)divisor), MinorUnits.Normalize(input));
}
