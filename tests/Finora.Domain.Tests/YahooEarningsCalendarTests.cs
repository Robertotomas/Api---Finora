using Finora.Application.Interfaces;
using Finora.Infrastructure.Services.MarketData;

namespace Finora.Domain.Tests;

public class YahooEarningsCalendarTests
{
    private static string Json(string earnings) =>
        $$$"""{"quoteSummary":{"result":[{"calendarEvents":{"maxAge":1,"earnings":{{{earnings}}}}}],"error":null}}""";

    [Fact]
    public void ReadsDateAndEstimate()
    {
        // Respostas reais (Apple e ASML)
        Assert.Equal(new EarningsDate(new DateOnly(2027, 1, 28), true),
            YahooEarningsCalendar.Parse(Json("""{"earningsDate":[{"raw":1801170000,"fmt":"2027-01-28"}],"isEarningsDateEstimate":true}""")));
        Assert.Equal(new EarningsDate(new DateOnly(2027, 1, 27), false),
            YahooEarningsCalendar.Parse(Json("""{"earningsDate":[{"raw":1801044000,"fmt":"2027-01-27"}],"isEarningsDateEstimate":false}""")));
    }

    [Fact]
    public void DateRangeIsAnEstimate() =>
        Assert.True(YahooEarningsCalendar.Parse(Json("""{"earningsDate":[{"raw":1801044000},{"raw":1801170000}],"isEarningsDateEstimate":false}"""))!.Estimated);

    [Theory]
    [InlineData("""{"quoteSummary":{"result":null,"error":{"code":"Not Found"}}}""")]
    [InlineData("""{"quoteSummary":{"result":[{"calendarEvents":{"earnings":{"earningsDate":[]}}}]}}""")]
    [InlineData("""{"quoteSummary":{"result":[{"calendarEvents":{}}]}}""")]
    [InlineData("{}")]
    public void WithoutDate_ReturnsNull(string json) => Assert.Null(YahooEarningsCalendar.Parse(json));
}
