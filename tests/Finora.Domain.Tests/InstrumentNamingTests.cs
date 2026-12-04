using Finora.Domain.Enums;
using Finora.Infrastructure.Services.MarketData;
using Xunit;

namespace Finora.Domain.Tests;

public class InstrumentNamingTests
{
    [Theory]
    [InlineData("Advanced Micro Devices, Inc.", "Advanced Micro Devices")]
    [InlineData("Apple Inc.", "Apple")]
    [InlineData("Sony Group Corporation", "Sony Group")]
    [InlineData("Mastercard Incorporated", "Mastercard")]
    [InlineData("SAP SE", "SAP")]
    [InlineData("Costco Wholesale Corporation", "Costco Wholesale")]
    [InlineData("Inc.", "Inc.")] // nunca fica vazio
    public void CleanCompanyName_RemoveFormaJuridica(string input, string expected)
        => Assert.Equal(expected, InstrumentNaming.CleanCompanyName(input));

    [Fact]
    public void Acao_ComNomeIgualAoTicker_FicaComNomeCompletoLimpo()
        => Assert.Equal("Advanced Micro Devices",
            InstrumentNaming.ImprovedName("AMD", "AMD", "AMD", InstrumentType.Stock, "Advanced Micro Devices, Inc."));

    [Fact]
    public void Acao_ComNomeJaBom_NaoMuda()
        => Assert.Null(InstrumentNaming.ImprovedName("Apple", "AAPL", "AAPL", InstrumentType.Stock, "Apple Inc."));

    [Fact]
    public void Etf_AbreviaturaContidaNoNomeCompleto_Substitui()
        => Assert.Equal("Vanguard S&P 500 UCITS ETF USD Accumulation",
            InstrumentNaming.ImprovedName("S&P 500", "VUAA", "VUAA.DE", InstrumentType.Etf, "Vanguard S&P 500 UCITS ETF USD Accumulation"));

    [Fact]
    public void Etf_NomeNaoContido_NaoMuda()
        => Assert.Null(InstrumentNaming.ImprovedName("S&P 500 IT Sector", "QDVE", "QDVE.DE", InstrumentType.Etf,
            "iShares S&P 500 Information Technology Sector UCITS ETF USD (Acc)"));

    [Fact]
    public void Etf_TickerComSufixo_Substitui()
        => Assert.Equal("iShares Core MSCI Europe UCITS ETF EUR (Acc)",
            InstrumentNaming.ImprovedName("IMAE.AS", "IMAE", "IMAE.AS", InstrumentType.Etf, "iShares Core MSCI Europe UCITS ETF EUR (Acc)"));

    [Fact]
    public void Acao_AbreviaturaNaoETicker_NaoMuda()
        // nas ações só se substitui o ticker: um nome escrito pelo utilizador fica
        => Assert.Null(InstrumentNaming.ImprovedName("Meta", "META2", "META2", InstrumentType.Stock, "Meta Platforms, Inc."));

    [Fact]
    public void SemNomeDoFornecedor_NaoMuda()
        => Assert.Null(InstrumentNaming.ImprovedName("AMD", "AMD", "AMD", InstrumentType.Stock, null));
}
