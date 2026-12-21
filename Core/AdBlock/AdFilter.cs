namespace BakasableNav;

/// <summary>Genre de ressource demandée par une page.</summary>
public enum AdResourceKind { SubDocument, Script, Image, Stylesheet, Media, Font, XmlHttpRequest, Ping, Other }

/// <summary>
/// Moteur de blocage des pubs : lit des listes Adblock Plus / uBlock et garde
/// les règles simples de la forme ||site^ (avec options), plus les exceptions qui visent
/// une partie d'un site (@@||site/lecteur.js) : sans elles, des pages et des vidéos seraient cassées.
/// L'objet ne change plus après Parse : on peut l'utiliser depuis plusieurs threads.
/// </summary>
public sealed class AdFilter
{
    private const int AllKinds = (1 << 9) - 1;

    /// <summary>Une règle. Plusieurs règles du même site forment une petite chaîne.</summary>
    private sealed class Rule
    {
        public bool Allow;
        public bool Important;
        public bool ThirdParty;
        public bool FirstParty;
        public string? Path; // exceptions seulement : début de l'adresse après le nom du site, avec * et ^
        public int KindMask = AllKinds;
        public string[]? IncludeDomains;
        public string[]? ExcludeDomains;
        public Rule? Next;
    }

    // Quelques fins à deux morceaux (co.uk...) pour trouver le « site » d'un hôte.
    private static readonly HashSet<string> TwoPartSuffixes = new(StringComparer.Ordinal)
    {
        "co.uk", "org.uk", "ac.uk", "gov.uk", "me.uk", "ltd.uk", "plc.uk", "net.uk",
        "com.au", "net.au", "org.au", "edu.au", "gov.au",
        "co.jp", "ne.jp", "or.jp", "ac.jp", "go.jp",
        "co.nz", "org.nz", "net.nz", "co.za", "org.za",
        "com.br", "net.br", "org.br", "com.ar", "com.mx", "com.co", "com.pe", "com.ve",
        "com.cn", "net.cn", "org.cn", "com.hk", "com.tw", "com.sg", "com.my", "com.ph", "com.vn",
        "co.in", "net.in", "org.in", "co.id", "co.kr", "or.kr", "co.il", "co.th",
        "com.tr", "com.ua", "com.pl", "com.eg", "com.sa", "com.ng", "co.ke",
    };

    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> TwoPartLookup =
        TwoPartSuffixes.GetAlternateLookup<ReadOnlySpan<char>>();

    public static AdFilter Empty { get; } = new(new Dictionary<string, Rule>(StringComparer.Ordinal), 0);

    private readonly Dictionary<string, Rule> _rules;
    private readonly Dictionary<string, Rule>.AlternateLookup<ReadOnlySpan<char>> _lookup;

    /// <summary>Nombre de règles gardées (blocage + exceptions).</summary>
    public int RuleCount { get; }

    private AdFilter(Dictionary<string, Rule> rules, int count)
    {
        _rules = rules;
        _lookup = rules.GetAlternateLookup<ReadOnlySpan<char>>();
        RuleCount = count;
    }

    // ---------------------------------------------------------------- Lecture

    /// <summary>Lit les lignes d'une ou plusieurs listes collées bout à bout.</summary>
    public static AdFilter Parse(IEnumerable<string> lines)
    {
        var rules = new Dictionary<string, Rule>(StringComparer.Ordinal);
        int count = 0;
        foreach (var raw in lines)
        {
            if (raw is null) continue;
            var span = raw.AsSpan().Trim();
            if (span.Length < 5) continue;

            bool allow = false;
            if (span[0] == '@')
            {
                if (!span.StartsWith("@@||", StringComparison.Ordinal)) continue;
                allow = true;
                span = span[2..];
            }
            if (!span.StartsWith("||", StringComparison.Ordinal)) continue;
            span = span[2..];

            // Règles cosmétiques ou de script : on ne les garde jamais.
            if (span.Contains('#')) continue;

            int end = allow ? span.IndexOfAny('^', '/', '$') : span.IndexOf('^');
            if (end < 0) continue;
            var host = span[..end];
            if (!IsValidHost(host)) continue;

            int dollar = span.LastIndexOf('$');
            ReadOnlySpan<char> options = dollar >= end ? span[(dollar + 1)..] : default;
            var path = dollar >= end ? span[end..dollar] : span[end..];
            bool wholeSite = path.Length == 0 || path is "^" or "/";
            if (!wholeSite && !allow) continue;

            var rule = ParseOptions(options, allow);
            if (rule is null) continue;
            if (!wholeSite) rule.Path = path.ToString().ToLowerInvariant();

            var key = host.ToString().ToLowerInvariant();
            rules.TryGetValue(key, out var head);
            rule.Next = head;
            rules[key] = rule;
            count++;
        }
        return new AdFilter(rules, count);
    }

    private static bool IsValidHost(ReadOnlySpan<char> host)
    {
        if (host.Length < 3 || host.Length > 253) return false;
        bool dot = false;
        char prev = '.';
        foreach (var c in host)
        {
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '.';
            if (!ok) return false;
            if (c == '.')
            {
                if (prev == '.') return false; // point au début ou deux points de suite
                dot = true;
            }
            prev = c;
        }
        return dot && prev != '.';
    }

    /// <summary>Lit les options d'une règle. Renvoie null si la règle doit être ignorée.</summary>
    private static Rule? ParseOptions(ReadOnlySpan<char> options, bool allow)
    {
        var rule = new Rule { Allow = allow };
        if (options.Length == 0) return rule;

        int include = 0, exclude = 0;
        bool hasPositiveKind = false;

        foreach (var range in options.Split(','))
        {
            var opt = options[range].Trim();
            if (opt.Length == 0) continue;

            string name, value = "";
            int eq = opt.IndexOf('=');
            if (eq >= 0)
            {
                name = opt[..eq].ToString().ToLowerInvariant();
                value = opt[(eq + 1)..].ToString();
            }
            else name = opt.ToString().ToLowerInvariant();

            switch (name)
            {
                case "third-party": case "3p":
                    rule.ThirdParty = true; continue;
                case "~third-party": case "1p": case "first-party":
                    if (!allow) return null;
                    rule.FirstParty = true; continue;
                case "important":
                    rule.Important = true; continue;
                case "match-case":
                    continue;
                case "all":
                    hasPositiveKind = true; include |= AllKinds; continue;
                case "domain": case "from":
                    if (!ParseDomains(value, rule)) return null;
                    continue;
            }

            bool negated = name.StartsWith('~');
            int bit = KindBit(negated ? name[1..] : name);
            if (bit == 0) return null; // option inconnue : on ignore la règle par sécurité
            if (negated) exclude |= bit;
            else { hasPositiveKind = true; include |= bit; }
        }

        int mask = (hasPositiveKind ? include : AllKinds) & ~exclude;
        if (mask == 0) return null;
        rule.KindMask = mask;
        return rule;
    }

    private static bool ParseDomains(string value, Rule rule)
    {
        List<string>? inc = null, exc = null;
        foreach (var part in value.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            var d = part.Trim().ToLowerInvariant();
            if (d.Length == 0) continue;
            if (d[0] == '~')
            {
                d = d[1..];
                if (d.Length == 0 || d.Contains('*') || d.Contains('/')) return false;
                (exc ??= new()).Add(d);
            }
            else
            {
                // Les domaines avec * ou / ou en expression régulière ne sont pas gérés.
                if (d.Contains('*') || d.Contains('/')) return false;
                (inc ??= new()).Add(d);
            }
        }
        rule.IncludeDomains = inc?.ToArray();
        rule.ExcludeDomains = exc?.ToArray();
        return true;
    }

    private static int KindBit(string name) => name switch
    {
        "script" => 1 << (int)AdResourceKind.Script,
        "image" => 1 << (int)AdResourceKind.Image,
        "stylesheet" or "css" => 1 << (int)AdResourceKind.Stylesheet,
        "xmlhttprequest" or "xhr" => 1 << (int)AdResourceKind.XmlHttpRequest,
        "subdocument" or "frame" => 1 << (int)AdResourceKind.SubDocument,
        "media" => 1 << (int)AdResourceKind.Media,
        "font" => 1 << (int)AdResourceKind.Font,
        "ping" => 1 << (int)AdResourceKind.Ping,
        "other" or "object" or "websocket" => 1 << (int)AdResourceKind.Other,
        _ => 0,
    };

    // ---------------------------------------------------------------- Décision

    /// <summary>
    /// requestHost : hôte de la ressource demandée. pageHost : hôte de la page
    /// (null pour une page interne). path : le reste de l'adresse. Renvoie true s'il faut bloquer.
    /// </summary>
    public bool ShouldBlock(string requestHost, string? pageHost, AdResourceKind kind, string path = "/")
    {
        if (RuleCount == 0 || string.IsNullOrEmpty(requestHost)) return false;

        var host = requestHost.AsSpan().TrimEnd('.');
        string? lowered = null;
        foreach (var c in host)
            if (c >= 'A' && c <= 'Z') { lowered = host.ToString().ToLowerInvariant(); host = lowered; break; }

        var fullHost = host; // hôte complet, pour le test « autre site »
        int kindBit = 1 << (int)kind;
        bool allowFound = false, blockFound = false;
        string? page = null; // hôte de la page en minuscules, calculé au besoin
        bool pageReady = false;
        int thirdState = -1; // -1 pas calculé, 0 même site, 1 autre site

        while (true)
        {
            if (_lookup.TryGetValue(host, out var rule))
            {
                for (; rule is not null; rule = rule.Next)
                {
                    if ((rule.KindMask & kindBit) == 0) continue;
                    if (rule.Allow ? allowFound : (blockFound && !rule.Important)) continue; // rien de neuf

                    if (rule.IncludeDomains is not null || rule.ExcludeDomains is not null)
                    {
                        if (!pageReady) { page = pageHost?.TrimEnd('.').ToLowerInvariant(); pageReady = true; }
                        if (!DomainsMatch(rule, page)) continue;
                    }
                    if (rule.ThirdParty || rule.FirstParty)
                    {
                        if (thirdState < 0)
                        {
                            if (!pageReady) { page = pageHost?.TrimEnd('.').ToLowerInvariant(); pageReady = true; }
                            thirdState = (page is null || SiteOf(page) != SiteOf(fullHost)) ? 1 : 0;
                        }
                        if (thirdState == (rule.ThirdParty ? 0 : 1)) continue;
                    }
                    if (rule.Path is not null && !PathMatches(rule.Path, path)) continue;

                    if (rule.Allow) allowFound = true;
                    else if (rule.Important) return true;
                    else blockFound = true;
                }
            }

            int dot = host.IndexOf('.');
            if (dot < 0) break;
            var next = host[(dot + 1)..];
            if (next.IndexOf('.') < 0) break; // on s'arrête à deux morceaux
            host = next;
        }
        return blockFound && !allowFound;
    }

    /// <summary>
    /// « /lecteur/*.js » : l'adresse doit commencer par ce modèle. * = n'importe quoi,
    /// ^ = un séparateur (/, ?, &amp;… ou la fin), | à la fin = rien après.
    /// </summary>
    private static bool PathMatches(ReadOnlySpan<char> pattern, ReadOnlySpan<char> path)
    {
        int p = 0, s = 0, star = -1, mark = 0;
        while (true)
        {
            if (p == pattern.Length) return true; // le reste de l'adresse est libre
            char c = pattern[p];
            if (c == '*') { star = ++p; mark = s; continue; }
            if (c == '|' && p == pattern.Length - 1 && s == path.Length) return true;
            if (c == '^' && s == path.Length && p == pattern.Length - 1) return true;

            if (s < path.Length && (c == '^' ? IsSeparator(path[s]) : char.ToLowerInvariant(path[s]) == c)) { p++; s++; continue; }
            if (star < 0 || mark >= path.Length) return false;
            p = star; // on allonge ce que * recouvre et on réessaie
            s = ++mark;
        }
    }

    private static bool IsSeparator(char c) => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.' or '%');

    private static bool DomainsMatch(Rule rule, string? page)
    {
        if (rule.IncludeDomains is not null)
        {
            if (page is null || !InAny(rule.IncludeDomains, page)) return false;
        }
        if (rule.ExcludeDomains is not null && page is not null && InAny(rule.ExcludeDomains, page))
            return false;
        return true;
    }

    private static bool InAny(string[] domains, string page)
    {
        foreach (var d in domains)
        {
            if (page.Length == d.Length ? page == d
                : page.Length > d.Length && page[page.Length - d.Length - 1] == '.' && page.EndsWith(d, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    // « Site » d'un hôte : les deux derniers morceaux, ou trois pour co.uk, com.au...
    private static string SiteOf(ReadOnlySpan<char> host)
    {
        int last = host.LastIndexOf('.');
        if (last < 0) return host.ToString();
        // Adresse IP : on garde tout.
        if (host[last + 1] >= '0' && host[last + 1] <= '9') return host.ToString();
        int second = host[..last].LastIndexOf('.');
        if (second < 0) return host.ToString();
        var two = host[(second + 1)..];
        if (TwoPartLookup.Contains(two))
        {
            int third = host[..second].LastIndexOf('.');
            return third < 0 ? host.ToString() : host[(third + 1)..].ToString();
        }
        return two.ToString();
    }
}
