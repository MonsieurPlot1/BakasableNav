using System.Net;

namespace BakasableNav;

/// <summary>
/// Outils pour reconnaître un « site » à partir d'une adresse :
/// www.discord.com, cdn.discord.com et discord.com = le même site « discord.com ».
/// </summary>
public static class SiteHelper
{
    // Fins d'adresse en deux morceaux les plus courantes (bbc.co.uk → site « bbc.co.uk »).
    private static readonly HashSet<string> TwoPartSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "co.uk", "org.uk", "ac.uk", "gov.uk", "com.au", "net.au", "org.au", "co.nz",
        "co.jp", "ne.jp", "com.br", "com.mx", "com.tr", "co.za", "co.in", "com.cn", "com.ar", "co.kr",
    };

    public static string SiteOf(string host)
    {
        host = host.Trim().TrimStart('.').ToLowerInvariant();
        if (IPAddress.TryParse(host.Trim('[', ']'), out _)) return host;

        var parts = host.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 2) return host;

        int take = TwoPartSuffixes.Contains(parts[^2] + "." + parts[^1]) ? 3 : 2;
        return string.Join('.', parts[^take..]);
    }

    public static bool IsKept(string hostOrCookieDomain, ICollection<string> keptSites) =>
        keptSites.Contains(SiteOf(hostOrCookieDomain));

    /// <summary>Adresses locales (box internet, NAS, serveur de dev) : pas de HTTPS forcé.</summary>
    public static bool IsLocalHost(string host)
    {
        host = host.ToLowerInvariant();
        if (host == "localhost" || !host.Contains('.')) return true;
        if (host.EndsWith(".local") || host.EndsWith(".lan") || host.EndsWith(".home") ||
            host.EndsWith(".internal") || host.EndsWith(".localhost")) return true;

        if (!IPAddress.TryParse(host.Trim('[', ']'), out var ip)) return false;
        if (IPAddress.IsLoopback(ip)) return true;

        var b = ip.GetAddressBytes();
        if (b.Length == 4)
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                   (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);

        return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal;
    }
}
