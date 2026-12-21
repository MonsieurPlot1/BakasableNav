namespace BakasableNav;

/// <summary>Une ligne sous la barre d'adresse : elle ouvre une page (Url) ou donne un résultat (Value).</summary>
public sealed record SearchSuggestion(string Glyph, string Title, string Detail, string? Url, string? Value = null);

/// <summary>
/// La « recherche Bakasable » : le navigateur répond lui-même aux calculs et envoie les raccourcis
/// (« yt minecraft ») au bon site. Tout se passe sur ce PC : rien n'est envoyé pendant qu'on tape.
/// </summary>
public static class SmartSearch
{
    /// <summary>
    /// Ce que la recherche Bakasable propose pour ce texte ; la première ligne est celle de la touche Entrée.
    /// Liste vide : rien de spécial, c'est une adresse ou une recherche normale.
    /// </summary>
    public static IReadOnlyList<SearchSuggestion> Suggest(string input, AppSettings settings)
    {
        var text = input.Trim();
        if (text.Length == 0) return [];

        if (Calculator.TryEvaluate(text, out var result))
            return
            [
                new("\uE8EF", "= " + Calculator.Display(result), "Entrée pour garder le résultat", null, Calculator.Plain(result)),
                Normal(text, settings),
            ];

        int space = text.IndexOf(' ');
        var key = space < 0 ? text : text[..space];
        var query = space < 0 ? "" : text[(space + 1)..].Trim();
        if (Find(key, settings) is not { } shortcut) return [];

        return
        [
            query.Length > 0
                ? new("\uE721", query, "Chercher sur " + shortcut.Name, shortcut.SearchUrlFor(query, settings.SearchUrl))
                : new("\uE774", shortcut.Name, "Ouvrir le site, ou continue à taper pour chercher", shortcut.HomeUrl()),
            Normal(text, settings),
        ];
    }

    // Tes raccourcis passent avant ceux du navigateur : tu peux remplacer « g » par ce que tu veux.
    private static SearchShortcut? Find(string key, AppSettings settings) =>
        settings.Shortcuts.Concat(SearchShortcut.BuiltIn)
            .FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));

    private static SearchSuggestion Normal(string text, AppSettings settings)
    {
        var host = Uri.TryCreate(settings.SearchUrl.Replace("{0}", ""), UriKind.Absolute, out var uri) ? uri.Host : "";
        return new("\uE721", text, "Chercher sur " + (host == "duckduckgo.com" ? "DuckDuckGo" : host),
            settings.SearchUrl.Replace("{0}", Uri.EscapeDataString(text)));
    }
}
