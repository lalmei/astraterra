using System.Runtime.CompilerServices;
using System.Text.Json;
using AstraTerra.Infrastructure;

namespace AstraTerra.Tests;

/// <summary>
/// Hands the shipped English lang file to <see cref="AstraLang"/> before any test runs, so text
/// built outside the game reads as a player on an English client would see it.
/// </summary>
internal static class EnglishLangFixture
{
    [ModuleInitializer]
    internal static void Load()
        => AstraLang.UseFallbackTable(Read(Path.Combine(RepositoryRoot(), "assets", "astraterra", "lang", "en.json")));

    private static Dictionary<string, string> Read(string path)
        => JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))
           ?? throw new InvalidOperationException($"{path} is empty.");

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AstraTerra.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("AstraTerra.sln was not found above the test output.");
    }
}
