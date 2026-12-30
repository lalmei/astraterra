using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace AstraTerra.Infrastructure;

/// <summary>
/// Every player-facing string goes through here, so it can be read in the player's own language.
/// </summary>
/// <remarks>
/// On the client the game's current language is the player's, and <see cref="Get"/> is
/// <see cref="Lang.Get"/>. On the server one process answers players who each have a language of
/// their own, so a handler that answers a player opens <see cref="For(IServerPlayer)"/> (or
/// <see cref="For(string)"/> with a command's language code) around its work, and every string built
/// inside that scope comes out in that player's language through <see cref="Lang.GetL"/>. Packets
/// and commands are handled one at a time on the server's main thread, which is what makes a
/// thread-local scope enough.
/// </remarks>
public static class AstraLang
{
    public const string Domain = "astraterra:";

    [ThreadStatic]
    private static string? scopedLanguage;

    private static IReadOnlyDictionary<string, string>? fallbackTable;

    /// <summary>The text for <paramref name="key"/> (without the domain), formatted with <paramref name="args"/>.</summary>
    public static string Get(string key, params object?[] args)
    {
        var fullKey = Domain + key;
        if (!Lang.AvailableLanguages.ContainsKey(Lang.DefaultLocale))
        {
            return FromFallback(fullKey, args);
        }

        return scopedLanguage is null
            ? Lang.Get(fullKey, args!)
            : Lang.GetL(scopedLanguage, fullKey, args!);
    }

    /// <summary>
    /// Words to use when the game has loaded no language at all, which only happens outside the
    /// game: unit tests hand in the shipped <c>en.json</c> here. Null clears it.
    /// </summary>
    public static void UseFallbackTable(IReadOnlyDictionary<string, string>? table)
        => fallbackTable = table;

    private static string FromFallback(string fullKey, object?[] args)
    {
        if (fallbackTable is null || !fallbackTable.TryGetValue(fullKey, out var wording))
        {
            return fullKey;
        }

        return args.Length == 0 ? wording : string.Format(wording, args);
    }

    /// <summary>Answers in <paramref name="player"/>'s language until the returned scope is disposed.</summary>
    public static Scope For(IServerPlayer? player)
        => For(player?.LanguageCode);

    /// <summary>Answers in <paramref name="languageCode"/> until the returned scope is disposed; null keeps the current one.</summary>
    public static Scope For(string? languageCode)
    {
        var previous = scopedLanguage;
        if (!string.IsNullOrWhiteSpace(languageCode))
        {
            scopedLanguage = languageCode;
        }

        return new Scope(previous);
    }

    public readonly struct Scope : IDisposable
    {
        private readonly string? previous;

        internal Scope(string? previous) => this.previous = previous;

        public void Dispose() => scopedLanguage = previous;
    }
}
