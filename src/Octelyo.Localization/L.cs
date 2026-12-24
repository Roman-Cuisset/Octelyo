using System.Globalization;
using System.Resources;
using System.Text;

namespace Octelyo.Localization;

public sealed record LanguageOption(
    string Code,
    string NativeName,
    string DefaultRegionalFormat,
    string PluralFamily,
    bool IsCompleteInAlpha);

public enum PluralForm
{
    One,
    Few,
    Many,
    Other
}

/// <summary>
/// Centralized localization service for Octelyo.
/// Supports the 15-language catalog aligned with Moneta, with English (en-US) as fallback,
/// dynamic runtime switching, CLDR plural rules, and independent regional formatting.
/// </summary>
public static class L
{
    private static readonly ResourceManager ResourceManager =
        new("Octelyo.Localization.Resources.Strings", typeof(L).Assembly);

    private static readonly CultureInfo FallbackCulture = CultureInfo.GetCultureInfo("en-US");
    private static readonly Lock SyncLock = new();

    private static CultureInfo currentCulture = CultureInfo.GetCultureInfo("en-US");
    private static CultureInfo currentFormatCulture = CultureInfo.GetCultureInfo("en-US");
    private static string currentLanguageCode = "en-US";

    /// <summary>
    /// 15 target languages aligned with Moneta (C:\Users\stcui\Documents\moneta\docs\LOCALIZATION.md).
    /// In M1 (0.1.0-alpha), English (en-US) and French (fr-FR) have complete embedded catalogues;
    /// the remaining 13 languages are registered and fall back cleanly to English until M6.
    /// </summary>
    public static IReadOnlyList<LanguageOption> SupportedLanguages { get; } =
    [
        new("fr-FR", "Français", "fr-FR", "french", IsCompleteInAlpha: true),
        new("en-US", "English", "en-US", "germanic", IsCompleteInAlpha: true),
        new("ru", "Русский", "ru-RU", "east_slavic", IsCompleteInAlpha: false),
        new("de", "Deutsch", "de-DE", "germanic", IsCompleteInAlpha: false),
        new("es", "Español", "es-ES", "germanic", IsCompleteInAlpha: false),
        new("it", "Italiano", "it-IT", "germanic", IsCompleteInAlpha: false),
        new("pt", "Português", "pt-PT", "germanic", IsCompleteInAlpha: false),
        new("pl", "Polski", "pl-PL", "polish", IsCompleteInAlpha: false),
        new("be", "Беларуская", "be-BY", "east_slavic", IsCompleteInAlpha: false),
        new("uk", "Українська", "uk-UA", "east_slavic", IsCompleteInAlpha: false),
        new("nl", "Nederlands", "nl-NL", "germanic", IsCompleteInAlpha: false),
        new("cs", "Čeština", "cs-CZ", "czech", IsCompleteInAlpha: false),
        new("zh-Hans", "简体中文", "zh-CN", "none", IsCompleteInAlpha: false),
        new("ja", "日本語", "ja-JP", "none", IsCompleteInAlpha: false),
        new("tr", "Türkçe", "tr-TR", "germanic", IsCompleteInAlpha: false)
    ];

    public static event EventHandler? LanguageChanged;

    public static string LanguageCode
    {
        get
        {
            lock (SyncLock) return currentLanguageCode;
        }
    }

    public static CultureInfo Culture
    {
        get
        {
            lock (SyncLock) return currentCulture;
        }
    }

    public static CultureInfo FormatCulture
    {
        get
        {
            lock (SyncLock) return currentFormatCulture;
        }
    }

    public static void Initialize(string? configuredLanguageCode = null, string? configuredRegionalFormat = null)
    {
        var code = string.IsNullOrWhiteSpace(configuredLanguageCode)
            ? DetectSystemLanguage()
            : NormalizeLanguageCode(configuredLanguageCode);
        SetLanguage(code, configuredRegionalFormat, raiseEvent: false);
    }

    public static string DetectSystemLanguage(CultureInfo? uiCulture = null)
    {
        var candidate = uiCulture ?? CultureInfo.InstalledUICulture;
        return MatchSupportedLanguage(candidate) ?? "en-US";
    }

    public static string? MatchSupportedLanguage(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        var name = culture.Name;

        // Exact match first
        foreach (var option in SupportedLanguages)
        {
            if (string.Equals(option.Code, name, StringComparison.OrdinalIgnoreCase))
                return option.Code;
        }

        // Simplified Chinese canonical mapping
        if (name.StartsWith("zh-CN", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("zh-SG", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase))
        {
            return "zh-Hans";
        }

        // Two-letter ISO match (e.g. fr-BE -> fr-FR, en-GB -> en-US, de-CH -> de)
        var twoLetter = culture.TwoLetterISOLanguageName;
        foreach (var option in SupportedLanguages)
        {
            if (option.Code.StartsWith(twoLetter, StringComparison.OrdinalIgnoreCase) &&
                (option.Code.Length == 2 || option.Code[2] == '-'))
            {
                return option.Code;
            }
        }

        return null;
    }

    public static string NormalizeLanguageCode(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return "en-US";
        try
        {
            var matched = MatchSupportedLanguage(CultureInfo.GetCultureInfo(code));
            return matched ?? "en-US";
        }
        catch (CultureNotFoundException)
        {
            return "en-US";
        }
    }

    public static void SetLanguage(string languageCode, string? regionalFormatCode = null, bool raiseEvent = true)
    {
        var normalized = NormalizeLanguageCode(languageCode);
        var option = SupportedLanguages.First(o => string.Equals(o.Code, normalized, StringComparison.OrdinalIgnoreCase));
        var culture = SafeGetCulture(option.Code, FallbackCulture);
        var formatCulture = string.IsNullOrWhiteSpace(regionalFormatCode) ||
                            string.Equals(regionalFormatCode, "Auto", StringComparison.OrdinalIgnoreCase)
            ? SafeGetCulture(option.DefaultRegionalFormat, culture)
            : string.Equals(regionalFormatCode, "System", StringComparison.OrdinalIgnoreCase)
                ? CultureInfo.CurrentCulture
                : SafeGetCulture(regionalFormatCode, culture);

        lock (SyncLock)
        {
            currentLanguageCode = option.Code;
            currentCulture = culture;
            currentFormatCulture = formatCulture;
        }

        if (raiseEvent)
        {
            LanguageChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    public static string Get(string key, CultureInfo? cultureOverride = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var target = cultureOverride ?? Culture;

        var localized = ResourceManager.GetString(key, target);
        if (!string.IsNullOrEmpty(localized))
        {
            return localized.Normalize(NormalizationForm.FormC);
        }

        // Explicit fallback to English (en-US) per Mission 1 requirement.
        var fallback = ResourceManager.GetString(key, FallbackCulture);
        return !string.IsNullOrEmpty(fallback)
            ? fallback.Normalize(NormalizationForm.FormC)
            : key;
    }

    public static string Format(string key, params object[] args)
    {
        var template = Get(key);
        return string.Format(FormatCulture, template, args);
    }

    public static PluralForm GetPluralForm(long count, string? languageCode = null)
    {
        var code = languageCode is null ? LanguageCode : NormalizeLanguageCode(languageCode);
        var n = Math.Abs(count);
        var mod10 = n % 10;
        var mod100 = n % 100;

        var family = SupportedLanguages
            .FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase))?.PluralFamily
            ?? "germanic";

        return family switch
        {
            "french" => n <= 1 ? PluralForm.One : PluralForm.Other,
            "east_slavic" => mod10 == 1 && mod100 != 11
                ? PluralForm.One
                : mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14
                    ? PluralForm.Few
                    : PluralForm.Many,
            "polish" => n == 1
                ? PluralForm.One
                : mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14
                    ? PluralForm.Few
                    : PluralForm.Many,
            "czech" => n == 1
                ? PluralForm.One
                : n is >= 2 and <= 4
                    ? PluralForm.Few
                    : PluralForm.Many,
            "none" => PluralForm.Other,
            _ => n == 1 ? PluralForm.One : PluralForm.Other
        };
    }

    public static string FormatPlural(string baseKey, long count)
    {
        var form = GetPluralForm(count);
        var specificKey = $"{baseKey}.{form}";
        var value = ResourceManager.GetString(specificKey, Culture);
        if (string.IsNullOrEmpty(value))
        {
            value = ResourceManager.GetString($"{baseKey}.Other", Culture)
                    ?? ResourceManager.GetString(specificKey, FallbackCulture)
                    ?? ResourceManager.GetString($"{baseKey}.Other", FallbackCulture)
                    ?? baseKey;
        }
        return string.Format(FormatCulture, value.Normalize(NormalizationForm.FormC), count);
    }

    public static string FormatNumber(double value, string format = "N2") =>
        value.ToString(format, FormatCulture);

    public static string FormatDate(DateTimeOffset value, string format = "d") =>
        value.ToLocalTime().ToString(format, FormatCulture);

    public static IReadOnlyList<string> GetAllReferenceKeys()
    {
        var set = ResourceManager.GetResourceSet(FallbackCulture, createIfNotExists: true, tryParents: true);
        if (set is null) return [];
        var keys = new List<string>();
        foreach (System.Collections.DictionaryEntry entry in set)
        {
            if (entry.Key is string key) keys.Add(key);
        }
        keys.Sort(StringComparer.Ordinal);
        return keys;
    }

    public static IReadOnlyList<string> ValidateSatelliteCatalogue(string languageCode)
    {
        var errors = new List<string>();
        var targetCulture = CultureInfo.GetCultureInfo(languageCode);
        var baseSet = ResourceManager.GetResourceSet(FallbackCulture, createIfNotExists: true, tryParents: true);
        var targetSet = ResourceManager.GetResourceSet(targetCulture, createIfNotExists: true, tryParents: false);

        if (baseSet is null)
        {
            errors.Add("Reference en-US resource set is missing.");
            return errors;
        }
        if (targetSet is null)
        {
            errors.Add($"Satellite resource set '{languageCode}' is missing.");
            return errors;
        }

        foreach (System.Collections.DictionaryEntry entry in baseSet)
        {
            if (entry.Key is not string key) continue;
            var localized = targetSet.GetString(key);
            if (string.IsNullOrWhiteSpace(localized))
            {
                errors.Add($"[{languageCode}] Missing or empty key '{key}'.");
                continue;
            }
            if (!localized.IsNormalized(NormalizationForm.FormC))
            {
                errors.Add($"[{languageCode}] Key '{key}' is not Unicode NFC normalized.");
            }
        }
        return errors;
    }

    private static CultureInfo SafeGetCulture(string name, CultureInfo fallback)
    {
        try
        {
            return CultureInfo.GetCultureInfo(name);
        }
        catch (CultureNotFoundException)
        {
            return fallback;
        }
    }
}
