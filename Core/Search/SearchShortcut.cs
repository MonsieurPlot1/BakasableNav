using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace BakasableNav;

/// <summary>
/// Un raccourci de recherche : « yt minecraft » cherche « minecraft » sur YouTube.
/// Dans <see cref="Url"/>, {0} est remplacé par ce qui est cherché. Sans {0} (site ajouté à la main avec
/// juste son adresse), la recherche passe par le moteur habituel, limitée à ce site.
/// </summary>
public sealed partial class SearchShortcut
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";

    /// <summary>Page à ouvrir pour le mot tout seul, quand ce n'est pas l'accueil du site.</summary>
    [JsonIgnore]
    public string? Home { get; init; }

    /// <summary>
    /// Fournis avec le navigateur. Des mots courts qu'on ne tape pas au début d'une vraie recherche
    /// (« steam » ou « map » gêneraient, « stm » et « gmap » non).
    /// </summary>
    public static IReadOnlyList<SearchShortcut> BuiltIn { get; } =
    [
        new() { Key = "yt",   Name = "YouTube",     Url = "https://www.youtube.com/results?search_query={0}" },
        new() { Key = "tw",   Name = "Twitch",      Url = "https://www.twitch.tv/search?term={0}" },
        new() { Key = "wiki", Name = "Wikipédia",   Url = "https://fr.wikipedia.org/w/index.php?search={0}" },
        new() { Key = "g",    Name = "Google",      Url = "https://www.google.com/search?q={0}" },
        new() { Key = "img",  Name = "Images",      Url = "https://duckduckgo.com/?q={0}&iax=images&ia=images" },
        new() { Key = "gmap", Name = "Google Maps", Url = "https://www.google.com/maps/search/{0}", Home = "https://www.google.com/maps" },
        new() { Key = "trad", Name = "Traduction",  Url = "https://translate.google.com/?sl=auto&tl=fr&op=translate&text={0}" },
        new() { Key = "stm",  Name = "Steam",       Url = "https://store.steampowered.com/search/?term={0}" },
        new() { Key = "rbx",  Name = "Roblox",      Url = "https://www.roblox.com/discover/?Keyword={0}" },
        new() { Key = "rdt",  Name = "Reddit",      Url = "https://www.reddit.com/search/?q={0}" },
        new() { Key = "gh",   Name = "GitHub",      Url = "https://github.com/search?q={0}&type=repositories" },
        new() { Key = "amz",  Name = "Amazon",      Url = "https://www.amazon.fr/s?k={0}" },
    ];

    /// <summary>Accueil du site, pour le raccourci tapé tout seul.</summary>
    public string HomeUrl() => Home ?? (Uri.TryCreate(Url.Replace("{0}", ""), UriKind.Absolute, out var uri)
        ? uri.GetLeftPart(UriPartial.Authority) + "/"
        : Url);

    public string SearchUrlFor(string query, string engineUrl)
    {
        if (Url.Contains("{0}")) return Url.Replace("{0}", Uri.EscapeDataString(query));
        var host = Uri.TryCreate(Url, UriKind.Absolute, out var uri) ? WithoutWww(uri.Host) : Name;
        return engineUrl.Replace("{0}", Uri.EscapeDataString($"site:{host} {query}"));
    }

    /// <summary>
    /// Fabrique un raccourci à partir de ce qui est tapé dans les réglages. L'adresse peut être juste un site
    /// (leboncoin.fr), ou l'adresse d'une page de résultats pour le mot « test » : on y reconnaît l'endroit
    /// où mettre la recherche. Renvoie null, avec une explication, si ça ne va pas.
    /// </summary>
    public static SearchShortcut? Create(string key, string address, out string error)
    {
        key = key.Trim().ToLowerInvariant();
        address = address.Trim();
        if (!KeyFormat().IsMatch(key))
        {
            error = "Le mot : 1 à 12 lettres ou chiffres, sans espace.";
            return null;
        }

        address = address.Replace("{0}", "test").Replace("%s", "test");
        if (!address.Contains("://")) address = "https://" + address;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
            !uri.Host.Contains('.') || uri.Host.EndsWith('.'))
        {
            error = "Cette adresse n'est pas valable. Exemple : leboncoin.fr";
            return null;
        }

        var site = uri.GetLeftPart(UriPartial.Authority);
        var path = uri.AbsoluteUri[site.Length..];
        error = "";
        return new SearchShortcut
        {
            Key = key,
            Name = WithoutWww(uri.Host),
            Url = site + TestWord().Replace(path, "{0}", 1),
        };
    }

    private static string WithoutWww(string host) =>
        host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;

    [GeneratedRegex(@"^[\p{L}\p{N}]{1,12}$")]
    private static partial Regex KeyFormat();

    // Le mot « test » tout seul dans l'adresse : ?q=test, /recherche/test
    [GeneratedRegex(@"(?<=[=/])test(?=$|[&/#?])", RegexOptions.IgnoreCase)]
    private static partial Regex TestWord();
}
