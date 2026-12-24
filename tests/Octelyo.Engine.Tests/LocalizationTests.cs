using System.Globalization;
using Octelyo.Localization;

namespace Octelyo.Engine.Tests;

public sealed class LocalizationTests
{
    [Fact]
    public void RegistersAll15MonetaAlignedLanguages()
    {
        string[] expected =
        [
            "fr-FR", "en-US", "ru", "de", "es", "it", "pt", "pl",
            "be", "uk", "nl", "cs", "zh-Hans", "ja", "tr"
        ];

        Assert.Equal(15, L.SupportedLanguages.Count);
        Assert.Equal(expected, L.SupportedLanguages.Select(l => l.Code).ToArray());
    }

    [Fact]
    public void FrenchAndEnglishCataloguesAreCompleteAndNfcNormalized()
    {
        var keys = L.GetAllReferenceKeys();
        Assert.NotEmpty(keys);

        var frenchErrors = L.ValidateSatelliteCatalogue("fr-FR");
        Assert.Empty(frenchErrors);
    }

    [Fact]
    public void UnfinishedLanguagesFallBackCleanlyToEnglish()
    {
        L.SetLanguage("ja", raiseEvent: false);
        Assert.Equal("Home", L.Get("Nav.Home"));
        Assert.Equal("Settings", L.Get("Nav.Settings"));

        L.SetLanguage("fr-FR", raiseEvent: false);
        Assert.Equal("Accueil", L.Get("Nav.Home"));
        Assert.Equal("Paramètres", L.Get("Nav.Settings"));

        L.SetLanguage("en-US", raiseEvent: false);
    }

    [Theory]
    [InlineData("zh-CN", "zh-Hans")]
    [InlineData("zh-SG", "zh-Hans")]
    [InlineData("fr-BE", "fr-FR")]
    [InlineData("en-GB", "en-US")]
    [InlineData("de-CH", "de")]
    [InlineData("ar-SA", "en-US")] // Unsupported falls back to English
    public void SystemLanguageDetectionMapsCorrectlyWithEnglishFallback(string input, string expected)
    {
        var detected = L.DetectSystemLanguage(CultureInfo.GetCultureInfo(input));
        Assert.Equal(expected, detected);
    }

    [Theory]
    [InlineData("fr-FR", 0, PluralForm.One)]
    [InlineData("fr-FR", 1, PluralForm.One)]
    [InlineData("fr-FR", 2, PluralForm.Other)]
    [InlineData("en-US", 0, PluralForm.Other)]
    [InlineData("en-US", 1, PluralForm.One)]
    [InlineData("ru", 1, PluralForm.One)]
    [InlineData("ru", 3, PluralForm.Few)]
    [InlineData("ru", 11, PluralForm.Many)]
    [InlineData("ru", 21, PluralForm.One)]
    [InlineData("pl", 1, PluralForm.One)]
    [InlineData("pl", 2, PluralForm.Few)]
    [InlineData("pl", 5, PluralForm.Many)]
    [InlineData("cs", 1, PluralForm.One)]
    [InlineData("cs", 4, PluralForm.Few)]
    [InlineData("cs", 5, PluralForm.Many)]
    [InlineData("ja", 1, PluralForm.Other)]
    [InlineData("zh-Hans", 5, PluralForm.Other)]
    public void CldrPluralRulesMatchLanguageFamily(string lang, long count, PluralForm expected)
    {
        Assert.Equal(expected, L.GetPluralForm(count, lang));
    }

    [Fact]
    public void LanguageChangedEventFiresAndFormatCultureUpdatesIndependently()
    {
        var fired = false;
        void Handler(object? sender, EventArgs args) => fired = true;
        L.LanguageChanged += Handler;
        try
        {
            L.SetLanguage("fr-FR", "en-US");
            Assert.True(fired);
            Assert.Equal("fr-FR", L.LanguageCode);
            Assert.Equal("en-US", L.FormatCulture.Name);
            Assert.Equal("1,234.56", L.FormatNumber(1234.56));
        }
        finally
        {
            L.LanguageChanged -= Handler;
            L.SetLanguage("en-US", raiseEvent: false);
        }
    }
}
