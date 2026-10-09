using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace Sims4ModManager.Core.Localization;

/// <summary>
/// UI texts. English is the source language and doubles as the key; other languages come from an
/// embedded dictionary (Localization/de.json: English text → translation). Missing entries fall back
/// to English, so an incomplete translation never shows empty text. English is the default language;
/// German is optional and only applies when explicitly selected (settings, or <see cref="German"/> here).
/// </summary>
public static class L
{
    public const string German = "de";
    public const string English = "en";

    private static Dictionary<string, string> _texts = new();

    public static string Language { get; private set; } = English;

    public static bool IsGerman => Language == German;

    /// <summary>Culture for dates and numbers in the current language.</summary>
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en-US");

    /// <summary>Switches the language (call once at startup, before any UI is created).</summary>
    public static void Use(string? language)
    {
        Language = language == German ? German : English;
        Culture = CultureInfo.GetCultureInfo(Language == English ? "en-US" : "de-DE");
        _texts = Language == English ? new Dictionary<string, string>() : LoadMutable(Language);
    }

    /// <summary>Translates an English text.</summary>
    public static string T(string english) =>
        english.Length > 0 && _texts.TryGetValue(english, out var text) ? text : english;

    /// <summary>Translates an English format string ("{0} mods found") and fills it in.</summary>
    public static string F(string englishFormat, params object?[] args) =>
        string.Format(Culture, T(englishFormat), args);

    /// <summary>Exact lookup without fallback (for tests and the UI translator).</summary>
    public static bool TryTranslate(string english, out string text) => _texts.TryGetValue(english, out text!);

    public static IReadOnlyDictionary<string, string> Load(string language)
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream($"Sims4ModManager.Core.Localization.{language}.json");
        if (stream is null)
            return new Dictionary<string, string>();
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? new Dictionary<string, string>();
    }

    private static Dictionary<string, string> LoadMutable(string language) => new(Load(language));
}
