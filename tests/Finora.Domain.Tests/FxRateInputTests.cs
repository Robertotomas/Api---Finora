using Finora.Infrastructure.Services;
using Xunit;

namespace Finora.Domain.Tests;

/// <summary>
/// Validação das entradas do serviço de câmbios: o texto da moeda e as datas vêm do cliente
/// (importação/histórico) e não podem gerar chaves de cache ilimitadas.
/// </summary>
public class FxRateInputTests
{
    [Theory]
    [InlineData("usd", "USD")]
    [InlineData(" GBP ", "GBP")]
    [InlineData("EUR", "EUR")]
    public void NormalizeCurrency_AceitaCodigosIso(string input, string expected)
        => Assert.Equal(expected, FxRateService.NormalizeCurrency(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("US")]
    [InlineData("USDT")]
    [InlineData("U$D")]
    [InlineData("XXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXXX")]
    [InlineData("€UR")]
    public void NormalizeCurrency_RejeitaTextoInvalido(string? input)
        => Assert.Null(FxRateService.NormalizeCurrency(input));

    [Fact]
    public void ClampRange_LimitaAoIntervaloDoBce()
    {
        var today = new DateOnly(2026, 12, 4);
        var r = FxRateService.ClampRange(new DateOnly(1900, 1, 1), new DateOnly(2100, 1, 1), today);
        Assert.Equal((FxRateService.MinFxDate, today), r);
    }

    [Fact]
    public void ClampRange_IntervaloVazio_DevolveNull()
    {
        var today = new DateOnly(2026, 12, 4);
        Assert.Null(FxRateService.ClampRange(new DateOnly(2030, 1, 1), new DateOnly(2031, 1, 1), today));
        Assert.Null(FxRateService.ClampRange(new DateOnly(2020, 5, 2), new DateOnly(2020, 5, 1), today));
    }

    [Fact]
    public void ClampRange_IntervaloNormal_NaoMuda()
    {
        var today = new DateOnly(2026, 12, 4);
        var from = new DateOnly(2024, 1, 2);
        var to = new DateOnly(2025, 6, 30);
        Assert.Equal((from, to), FxRateService.ClampRange(from, to, today));
    }
}
