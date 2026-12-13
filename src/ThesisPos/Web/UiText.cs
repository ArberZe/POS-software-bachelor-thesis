using System.Globalization;
using System.Text.Json;

namespace ThesisPos.Web;

public sealed class UiOptions(IConfiguration configuration)
{
    public bool ShowLanguageSelector { get; } = configuration.GetValue("Leva:Ui:ShowLanguageSelector", true);
    public string SelectLanguage(string? preference) => ShowLanguageSelector && preference == "sr" ? "sr" : "sq";
}

// Presentation only: protocol identifiers and stored fiscal records are never translated.
public static class UiText
{
    public const string CookieName = "LevaSef.Language";
    public static string Language => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "sr" ? "sr" : "sq";
    public static readonly IReadOnlyDictionary<string, Dictionary<string, string>> Catalog = Load();
    private static Dictionary<string, Dictionary<string, string>> Load()
    {
        using var stream = typeof(UiText).Assembly.GetManifestResourceStream("ThesisPos.Web.translations.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(stream)!;
    }
    public static string T(string key) => Catalog.TryGetValue(key, out var entry) ? entry[Language] : key;
    // Translate known demonstration content for display without rewriting signed records
    // or guessing that a slash in a business/product name separates languages.
    public static string Content(string value) => Catalog.TryGetValue("content:" + value, out var entry) ? entry[Language] : value;
    public static string Format(string key, params object?[] args) => string.Format(CultureInfo.InvariantCulture, T(key), args);
}
