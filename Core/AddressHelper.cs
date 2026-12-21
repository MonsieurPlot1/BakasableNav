namespace BakasableNav;

public static class AddressHelper
{
    /// <summary>
    /// Transforme ce qui est tapé dans la barre d'adresse en adresse web,
    /// ou en recherche si ça ne ressemble pas à une adresse. Renvoie null si c'est vide.
    /// </summary>
    public static string? ToUrl(string input, string searchUrl)
    {
        var text = input.Trim();
        if (text.Length == 0) return null;

        // Adresse complète : https://…, http://…, file://…
        if (Uri.TryCreate(text, UriKind.Absolute, out var direct) &&
            (direct.Scheme == Uri.UriSchemeHttps || direct.Scheme == Uri.UriSchemeHttp || direct.Scheme == Uri.UriSchemeFile))
            return direct.AbsoluteUri;

        return SiteUrl(text) ?? SearchFor(text, searchUrl);
    }

    /// <summary>Recherche de ce texte avec le moteur habituel.</summary>
    public static string SearchFor(string text, string searchUrl) =>
        searchUrl.Replace("{0}", Uri.EscapeDataString(text.Trim()));

    /// <summary>
    /// Adresse tapée sans http:// ni https:// : la même en HTTP, à proposer si le site ne sait pas faire de HTTPS.
    /// Null si le texte n'est pas une adresse de ce genre.
    /// </summary>
    public static string? HttpFallback(string input) =>
        SiteUrl(input.Trim()) is { } url && url.StartsWith("https://", StringComparison.Ordinal)
            ? "http://" + url["https://".Length..]
            : null;

    // « discord.com », « fr.wikipedia.org/wiki/… » : en HTTPS. « localhost:3000 », « 192.168.1.1 » (ta box) : en HTTP.
    private static string? SiteUrl(string text)
    {
        if (text.Any(char.IsWhiteSpace)) return null;
        int end = text.IndexOfAny(['/', '?', '#']);
        var name = end < 0 ? text : text[..end];
        if (name.Length == 0 || name.Contains('@') || name.EndsWith('.')) return null; // adresse mail, phrase
        if (!Uri.TryCreate("https://" + text, UriKind.Absolute, out var uri)) return null;

        var host = uri.Host;
        // Un mot tout seul est une recherche, sauf « localhost » et « livebox/ » (avec la barre).
        if (!host.Contains('.') && uri.HostNameType != UriHostNameType.IPv6 && host != "localhost" && end != text.Length - 1) return null;

        var labels = name.Split(':')[0].Split('.');
        if (labels[^1].Length > 0 && labels[^1].All(char.IsAsciiDigit))
        {
            // Se termine par un nombre : une vraie adresse IP (192.168.1.1), sinon une version (python3.12).
            if (labels.Length != 4 || !labels.All(l => byte.TryParse(l, out _))) return null;
        }
        else if (end < 0 && FileEndings.Contains(labels[^1]))
        {
            return null; // « node.js », « index.html » : on cherche
        }

        return SiteHelper.IsLocalHost(host) ? "http://" + uri.AbsoluteUri["https://".Length..] : uri.AbsoluteUri;
    }

    // Fins de noms de fichiers qui ne sont pas des fins de sites.
    private static readonly HashSet<string> FileEndings = new(StringComparer.OrdinalIgnoreCase)
    {
        "js", "ts", "css", "html", "htm", "php", "json", "xml", "txt", "exe", "dll", "bat", "ini", "cfg", "log",
        "lua", "jar", "png", "jpg", "jpeg", "gif", "mp3", "mp4", "wav", "pdf", "doc", "docx", "xls", "xlsx", "csv", "rar", "iso",
    };
}
