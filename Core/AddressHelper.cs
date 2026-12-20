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

        if (!text.Contains(' '))
        {
            // Serveur sur ce PC (localhost:3000…) : en HTTP.
            if ((text.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) || text.StartsWith("127.0.0.1")) &&
                Uri.TryCreate("http://" + text, UriKind.Absolute, out var local))
                return local.AbsoluteUri;

            // Nom de site (discord.com, fr.wikipedia.org/wiki/…) : en HTTPS.
            if (text.Contains('.') && !text.EndsWith('.') &&
                Uri.TryCreate("https://" + text, UriKind.Absolute, out var web) && web.Host.Contains('.'))
                return web.AbsoluteUri;
        }

        return string.Format(searchUrl, Uri.EscapeDataString(text));
    }
}
