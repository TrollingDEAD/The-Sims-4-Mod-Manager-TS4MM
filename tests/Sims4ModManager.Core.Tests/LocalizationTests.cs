using Sims4ModManager.Core.Localization;

namespace Sims4ModManager.Core.Tests;

/// <summary>L is global state: these tests must not run in parallel with tests that check German texts.</summary>
[CollectionDefinition("Localization", DisableParallelization = true)]
public class LocalizationCollection { }

[Collection("Localization")]
public class LocalizationTests
{

    [Fact]
    public void EnglishIsTheSourceAndGermanIsOptional()
    {
        try
        {
            L.Use(L.English);
            Assert.Equal("Hair", L.T("Hair"));
            Assert.Equal("3 mods", L.F("{0} mods", 3));
            L.Use(L.German);
            Assert.Equal("Haare", L.T("Hair"));
            Assert.Equal("Untranslated text", L.T("Untranslated text"));
            Assert.Equal("3 Mods", L.F("{0} mods", 3));
        }
        finally
        {
            L.Use(L.English);
        }
    }

    [Fact]
    public void GermanDictionaryKeepsPlaceholders()
    {
        var german = L.Load(L.German);
        Assert.NotEmpty(german);
        foreach (var (english, text) in german)
        {
            var expected = System.Text.RegularExpressions.Regex.Matches(english, @"\{\d+[^}]*\}").Select(m => m.Value).OrderBy(v => v);
            var actual = System.Text.RegularExpressions.Regex.Matches(text, @"\{\d+[^}]*\}").Select(m => m.Value).OrderBy(v => v);
            Assert.True(expected.SequenceEqual(actual), $"Placeholders differ: „{english}“ → „{text}“");
        }
    }
}
