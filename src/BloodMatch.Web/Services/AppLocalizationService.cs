using System.Globalization;
using System.Resources;

namespace BloodMatch.Web.Services;

/// <summary>
/// Circuit-scoped bilingual (English / Filipino) localization service backed by
/// embedded .resx resource files (Resources/AppStrings.resx & AppStrings.fil.resx).
/// </summary>
public sealed class AppLocalizationService
{
    private static readonly ResourceManager ResourceMgr =
        new("BloodMatch.Web.Resources.AppStrings", typeof(AppLocalizationService).Assembly);

    private static readonly CultureInfo EnglishCulture = new("en");
    private static readonly CultureInfo FilipinoCulture = new("fil");

    public CultureInfo CurrentCulture { get; private set; } = EnglishCulture;

    public bool IsFilipino => string.Equals(CurrentCulture.TwoLetterISOLanguageName, "fil", StringComparison.OrdinalIgnoreCase);

    public string CurrentCode => IsFilipino ? "FIL" : "EN";

    public event Action? OnLanguageChanged;

    public string this[string key] => Get(key);

    public string Get(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return string.Empty;
        }

        return ResourceMgr.GetString(key, CurrentCulture)
            ?? ResourceMgr.GetString(key, EnglishCulture)
            ?? key;
    }

    public void SetLanguage(string code)
    {
        var next = string.Equals(code, "fil", StringComparison.OrdinalIgnoreCase)
            || string.Equals(code, "tl", StringComparison.OrdinalIgnoreCase)
            ? FilipinoCulture
            : EnglishCulture;

        if (Equals(next, CurrentCulture))
        {
            return;
        }

        CurrentCulture = next;
        OnLanguageChanged?.Invoke();
    }

    public void ToggleLanguage() => SetLanguage(IsFilipino ? "en" : "fil");
}
