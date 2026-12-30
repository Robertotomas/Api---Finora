using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Finora.Domain.Enums;
using Finora.Domain.Localization;
using Finora.Infrastructure.Services;

namespace Finora.Domain.Tests;

public class TextsTests
{
    private static string SourceRoot([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", "..", "src"));

    /// <summary>Textos que chegam ao utilizador: <c>T("…")</c>, <c>message = "…"</c>, exceções e validações.</summary>
    private static IEnumerable<string> UserFacingTexts()
    {
        var pattern = new Regex(
            """"(?:\bT\(|\bmessage = |\bMessage = \$?|(?:InvalidOperation|UnauthorizedAccess)Exception\(\s*\$?|ErrorMessage = |\bError = |: base\(|(?:Locked|Unavailable)Message = )"((?:[^"\\]|\\.)*)[\x22]"""");
        var files = Directory.EnumerateFiles(SourceRoot(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"[\\/](obj|bin|Migrations|Localization)[\\/]"));
        return files.SelectMany(f => pattern.Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value)).Distinct();
    }

    [Fact]
    public void EveryPortugueseTextHasAnEnglishTranslation()
    {
        using var _ = Texts.Use("en");
        // Só o que é claramente português (acentos/palavras frequentes); mensagens de configuração do servidor não contam.
        var portuguese = UserFacingTexts()
            .Where(t => Regex.IsMatch(t, "[áàâãéêíóôõúç]| (de|do|da|com|para|um|uma|os|as) ", RegexOptions.IgnoreCase))
            .Where(t => !Regex.IsMatch(t, "Stripe:|Stripe não|Postmark|sem itens"))
            .ToList();

        Assert.NotEmpty(portuguese);
        // Interpolações C# ({nome}) contam como valores: preenche-se com "X" e compara-se com os modelos.
        var missing = portuguese.Where(t =>
        {
            var filled = Regex.Replace(t, @"\{[^}]*\}", "X");
            return !Texts.English.ContainsKey(t) && Texts.Localize(filled) == filled;
        });
        Assert.Empty(missing);
    }

    [Fact]
    public void TranslationsKeepThePlaceholders()
    {
        static string Holes(string s) => string.Join(",", Regex.Matches(s, @"\{\d\}").Select(m => m.Value).Order());
        Assert.Empty(Texts.English.Where(e => Holes(e.Key) != Holes(e.Value)).Select(e => e.Key));
    }

    [Fact]
    public void Localize_TranslatesStoredNotifications_IncludingTheMonth()
    {
        const string stored = "As despesas de março ultrapassaram o orçamento de 1,200.00€.";
        Assert.Equal(stored, Texts.Localize(stored)); // português por defeito

        using var _ = Texts.Use("en");
        Assert.Equal("Your March expenses have exceeded the budget of €1,200.00.", Texts.Localize(stored));
        Assert.Equal("Ana left the household. The Couple plan has been cancelled.", Texts.Localize("Ana saiu do agregado. O plano Couple foi cancelado."));
        Assert.Equal("Reminder for tomorrow (05/01): Seguro: carro", Texts.Localize("Lembrete para amanhã (05/01): Seguro: carro"));
        Assert.Equal("Reminder for 12/01: Seguro", Texts.Localize("Lembrete para 12/01: Seguro"));
        Assert.Equal("Texto desconhecido", Texts.Localize("Texto desconhecido"));
    }

    [Fact]
    public void Use_RestoresThePreviousLanguage()
    {
        using (Texts.Use("en"))
        {
            using (Texts.Use("fr")) Assert.Equal("pt", Texts.Current); // desconhecido → português
            Assert.Equal("en", Texts.Current);
        }
        Assert.Equal("pt", Texts.Current);
    }

    [Fact]
    public void CategorySearch_FollowsTheLanguage()
    {
        Assert.Empty(TransactionCategoryLabels.MatchByQuery("groceries"));
        using var _ = Texts.Use("en");
        Assert.Equal([TransactionCategory.Groceries], TransactionCategoryLabels.MatchByQuery("groceries"));
        Assert.All(TransactionCategoryLabels.Labels.Values, l => Assert.True(Texts.English.ContainsKey(l), l));
    }

    [Fact]
    public void ReportMoney_InEnglish()
    {
        using var _ = Texts.Use("en");
        Assert.Equal("€5,550.00", MonthlyReportGenerationService.Money(5550m, "EUR"));
        Assert.Equal("-€150.00", MonthlyReportGenerationService.Money(-150m, "EUR"));
        Assert.Equal("99.50 USD", MonthlyReportGenerationService.Money(99.5m, "USD"));
        Assert.Equal("55.6%", MonthlyReportGenerationService.Pct(55.6m));
    }
}
