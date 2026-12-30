using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace AstraTerra.Tests.Data;

public sealed class FrenchLangTests
{
    private static readonly string[] Markup =
    [
        "<strong>", "</strong>", "<br>", "<i>", "</i>", "&bull;",
        @"<hk>[^<]*</hk>", "href=\"[^\"]*\"", @"\{\d+\}",
    ];

    [Fact]
    public void French_Has_Every_English_Key_In_The_Same_Order()
    {
        var english = Load("en.json");
        var french = Load("fr.json");

        Assert.Equal(english.Select(entry => entry.Key), french.Select(entry => entry.Key));
        Assert.All(french, entry => Assert.False(string.IsNullOrWhiteSpace(entry.Value), entry.Key));
    }

    [Fact]
    public void French_Keeps_The_Markup_Keys_Links_And_Placeholders_Of_The_English()
    {
        var english = Load("en.json").ToDictionary(entry => entry.Key, entry => entry.Value);

        foreach (var (key, text) in Load("fr.json"))
        {
            foreach (var pattern in Markup)
            {
                Assert.True(
                    Found(pattern, english[key]).SequenceEqual(Found(pattern, text)),
                    $"'{key}' does not keep the English {pattern}.");
            }
        }
    }

    private static IEnumerable<string> Found(string pattern, string text) =>
        Regex.Matches(text, pattern).Select(match => match.Value).Order(StringComparer.Ordinal);

    private static List<KeyValuePair<string, string>> Load(string file)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepositoryRoot, "assets/astraterra/lang", file)));

        return document.RootElement.EnumerateObject()
            .Select(property => new KeyValuePair<string, string>(property.Name, property.Value.GetString()!))
            .ToList();
    }

    private static string RepositoryRoot
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AstraTerra.sln")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName ?? throw new DirectoryNotFoundException("Could not locate repository root.");
        }
    }
}
