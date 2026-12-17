using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Midad.Engine;

/// <summary>What a flag is used for: the country's own flag, a province / city flag, or another (ensign, standard, ...).</summary>
public enum FlagKind { National, Political, Subdivision, Other }

/// <summary>What a Wikipedia page is: a "Flag of X" page, a "List of X flags" page (sections say what each flag is), or the country's own article (its infobox flag).</summary>
public enum PageKind { Flag, List, Article }

/// <summary>A search's result: the country, its flags, the pages read, and pages of province flags to read on demand.</summary>
public sealed record FlagSearch(string Name, string? Qid, List<WikiFlag> Flags, List<string> Pages, List<string> SubPages);

/// <summary>One flag from the chronological list on Wikipedia's "Flag of ..." page.</summary>
public sealed record WikiFlag(string Country, string FileTitle, int? From, int? To, bool Current, string State, string Caption, FlagKind Kind)
{
    /// <summary>Found in the box at the top of the page (today's flags), not in the history part.</summary>
    public bool FromTopBox { get; init; }
    /// <summary>The page section it was shown in ("Ba'athist Syria (1963–2024)"); searched like a name.</summary>
    public string Section { get; init; } = "";
    /// <summary>Another state this flag belonged to (Rhodesia, under Zimbabwe), else empty: the flag is named after it.</summary>
    public string Owner { get; init; } = "";
    /// <summary>From Wikidata: the state came after the country (Croatia after Yugoslavia), not before it.</summary>
    public bool Successor { get; init; }
    /// <summary>The small picture Wikipedia itself shows (already made, so it loads fast).</summary>
    public string? ThumbUrl { get; init; }
    /// <summary>Where it was found: "Wikipedia" or "Wikidata".</summary>
    public string Found { get; init; } = "Wikipedia";
    /// <summary>Every year in the top box's "Adopted" line (Germany: 1919, 1949, 1990).</summary>
    public int[] AdoptedYears { get; init; } = [];

    /// <summary>
    /// The picture drawn at this width, straight from Wikimedia's picture server (one request instead of two:
    /// Wikimedia allows only a few requests per second). SVG flags come back as PNG.
    /// </summary>
    public string Url(int width)
    {
        var name = FileTitle.Replace(' ', '_');
        var h = Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(name)));
        var e = Uri.EscapeDataString(name);
        var png = name.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ? ".png" : "";
        return $"https://upload.wikimedia.org/wikipedia/commons/thumb/{h[0]}/{h[..2]}/{e}/{width}px-{e}{png}";
    }

    /// <summary>The original file (used when it is smaller than the width asked for).</summary>
    public string OriginalUrl
    {
        get
        {
            var name = FileTitle.Replace(' ', '_');
            var h = Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(name)));
            return $"https://upload.wikimedia.org/wikipedia/commons/{h[0]}/{h[..2]}/{Uri.EscapeDataString(name)}";
        }
    }

    /// <summary>The separate periods of a flag used more than once (Syria's 1930 flag: 1930–1958, 1961–1963); empty for one period.</summary>
    public IReadOnlyList<(int From, int? To)> Periods { get; init; } = [];

    /// <summary>"1922 to 1953", "1984 to now", "1930 to 1958, 1961 to 1963", "" when unknown.</summary>
    public string Period => Periods.Count > 1 ? string.Join(", ", Periods.Select(p => Format(p.From, p.To, p.To == null))) : Format(From, To, Current);

    /// <summary>Whether the flag was in use in that year.</summary>
    public bool UsedIn(int year) => Periods.Count > 1
        ? Periods.Any(p => p.From <= year && year <= (p.To ?? DateTime.Now.Year))
        : From <= year && year <= (To ?? (Current ? DateTime.Now.Year : From));

    public static string Format(int? from, int? to, bool current) => (from, to) switch
    {
        ({ } f, { } t) when f == t => $"{f}",
        ({ } f, { } t) => $"{f} to {t}",
        ({ } f, null) => current ? $"{f} to now" : $"from {f}",
        (null, { } t) => $"until {t}",
        _ => current ? "now" : "",
    };
}

/// <summary>
/// Reads the flags of a country the way the user picks them by hand (per the user): Wikipedia's "Flag of ..." page,
/// whose history part shows every flag in order with its years. Each picture is a file on Wikimedia Commons.
/// </summary>
public static class WikiFlags
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        // compressed answers (pages are about 9x smaller), a few connections at once, no endless waits
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            MaxConnectionsPerServer = 3,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(10),
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
    }

    // icons and pictures on the page that are not flags
    private static readonly Regex NotAFlagFile = new(
        @"^(FIAV|IFIS|Symbol_|Commons-logo|Question_book|Wiki|Edit-clear|Ambox|Portal|Crystal|Nuvola|Text_document|Folder_Hexagonal|Increase|Decrease|Steady|Red_pog|Blue_pog|Flag_map|Lock-|OOjs|Padlock|Merge|Speakerlink|Sound|Loudspeaker|Gnome|P_vip|Searchtool|Disambig|Information)|construction|dimensions|_sheet|Hanging|_vertical|\(vertical\)|Proposed|proposal|Draft|^Vertical|_Vertical|Fictitious|Fictional|Fantasy|Hypothetical|Sketch|specification|Raising_a_Flag|barcode|Coat_of_arms|Emblem_of|_COA|Seal_of|logo|_map|Locator|orthographic|\.(jpe?g|gif|tif|webm|ogg|ogv|mp3)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // parts of the page that hold no flag history
    private static readonly Regex SkipSection = new(
        @"^(see also|references|notes|sources|further reading|external links|bibliography|citations|proposed|proposals|proposed designs|flag[- ]flying days|protocol|vertical flags|usage|display|in popular culture|gallery of proposals|etiquette|legal|law)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SubdivisionWords = new(
        @"\b(governorates?|provinces?|provincial|regions?|regional|oblasts?|krais?|districts?|count(y|ies)|prefectures?|cantons?|municipal(ity|ities)?|cit(y|ies)|towns?|departments?|voivodeships?|eyalets?|vilayets?|sanjaks?|beyliks?|banovinas?|banates?|constituent|federal units|socialist republics|soviet republics|union republics|member states|socialist republic of|soviet socialist republic|soviet federative|sfsr|ssr|asr|states and territories|federal states|subdivisions?|administrative|autonomous|emirates of|islands?|colonies)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex OtherWords = new(
        @"\b(ensign|naval|navy|war flag|merchant|jack|pennant|standard|president(ial)?|prime minister|royal|king's|queen's|monarch|sultan's|emir's|military|army|air force|armed forces|police|guard|ethnic|minority|minorities|party|movement|olympic|sports?|team|unofficial|variant|banner|governor|ministry|customs|pilot|yacht|commission|resistance|rebels?|insurgen\w*|front|liberation|revolution flag|people's flag|ministeri\w*|polizei|post|cut out|king of|queen of|div|division|brigade|regiment|battalion|squadron|fleet|corps|bureau|office|agency|prosecution|parliament|assembly|court|council of|maritime|civil defen[cs]e|forces|reserve|unification|youth|blue house)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex YearRange = new(
        @"(?<a>\b1[0-9]{3}|\b20[0-9]{2})\s*(?:–|—|-|−|to|until)\s*(?:(?:[0-9]{1,2}\s+)?(?:[A-Z][a-z]+\s+)?(?:[0-9]{1,2},?\s+)?)?(?<b>1[0-9]{3}\b|20[0-9]{2}\b|present|today|now|current)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Since = new(@"\b(?:since|adopted|from|introduced|in use since)\b[^.;]{0,40}?\b(?<a>1[0-9]{3}|20[0-9]{2})\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex FlagOf = new(@"\b(?:flag|ensign|banner)\s+of\s+(?:the\s+)?(?<s>[A-Z][^()\[\],;.]{2,60}?)(?=\s*(?:\(|,|;|\.|\band\b|\bused\b|\bduring\b|\bfrom\b|\bwith\b|\bwas\b|\bis\b|\bhas\b|\badopted\b|\bin\b|\bas\b|\bunder\b|$))", RegexOptions.Compiled);
    private static readonly Regex StateWords = new(
        @"\b(kingdom|republic|union|empire|reich|state|federation|commonwealth|duchy|principality|sultanate|emirate|caliphate|khedivate|khanate|confederation|dominion|mandate|protectorate|realm|tsardom|eyalet|government|dynasty|monarchy|regime|era)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// The flags on "Flag of {country}" (redirects followed: "Soviet Union" finds "Flag of the Soviet Union"),
    /// newest first; progress gets (done, total, what) as the page and pictures come in.
    /// </summary>
    public static async Task<(string Country, List<WikiFlag> Flags)> FetchAsync(string country, CancellationToken ct = default) =>
        await FetchAsync(country, true, ct);

    /// <summary>As above; withWikidata false reads only the Wikipedia page (fast), for showing results at once.</summary>
    public static async Task<(string Country, List<WikiFlag> Flags)> FetchAsync(string country, bool withWikidata, CancellationToken ct)
    {
        var r = await SearchAsync(country, withWikidata, ct);
        return (r.Name, r.Flags);
    }

    /// <summary>
    /// Every flag of a country (per the user): its "Flag of X" page and its "List of X flags" page (national and
    /// historical sections = national flags, political sections = political flags, governorates / provinces /
    /// states = province flags, standards / military / government = other flags), or, when neither exists, the
    /// flag in the country's own article ("Arab Islamic Republic"); then Wikidata's flags of the country and the
    /// states before it. A "Main article" link under a province section is kept in SubPages, read only when
    /// province flags are shown; one under the national section ("Flag of North Korea") is read now.
    /// </summary>
    public static async Task<FlagSearch> SearchAsync(string input, bool withWikidata, CancellationToken ct = default)
    {
        var place = await ResolveAsync(input, ct);
        if (place == null) return new FlagSearch(input.Trim(), null, [], [], []);
        if (Searches.TryGetValue(place.Name, out var known)) return known;
        // the country's states before it (one Wikidata query) while the pages come in
        var linTask = withWikidata && place.Qid != null ? LineageAsync(place.Qid, place.Name, ct) : Task.FromResult<Lineage?>(null);
        var fetched = await Task.WhenAll(place.Pages.Select(async p => (p.Kind, Page: await PageAsync(p.Title, ct))));
        var read = new List<string>();
        var pages = new List<ReadPage>();
        var article = new List<WikiFlag>();
        foreach (var (kind, (got, html)) in fetched)
        {
            if (html == null || read.Contains(got!)) continue;
            read.Add(got!);
            if (kind == PageKind.Article) { article.AddRange(ParseArticle(place.Name, html, place.Start, place.End)); continue; }
            var (items, links) = FlagPage.Read(html);
            pages.Add(new ReadPage(got!, kind, items, links));
        }
        // no page came (Wikipedia refused or is down): say so rather than show a part of the flags
        if (read.Count == 0 && place.Pages.Count > 0)
            throw new HttpRequestException("Wikipedia did not send the flag pages", null, System.Net.HttpStatusCode.TooManyRequests);
        var loaded = await linTask;
        var lin = loaded ?? Lineage.Bare(place.Name);
        var sorted = FlagSorter.Run(place.Name, lin, pages);
        // "National flags: Main articles: Flag of North Korea, Flag of South Korea": their own pages too, when the
        // country has no flag page of its own
        if (!pages.Any(p => p.Kind == PageKind.Flag) && sorted.FlagPages.Count > 0)
        {
            var more = await Task.WhenAll(sorted.FlagPages.Where(t => !read.Contains(t, StringComparer.OrdinalIgnoreCase)).Take(3).Select(t => PageAsync(t, ct)));
            foreach (var (got, html) in more)
            {
                if (html == null || read.Contains(got!)) continue;
                read.Add(got!);
                var (items, links) = FlagPage.Read(html);
                pages.Add(new ReadPage(got!, PageKind.Flag, items, links));
            }
            sorted = FlagSorter.Run(place.Name, lin, pages);
        }
        // no flag page at all: the flag in the country's own article ("Arab Islamic Republic")
        var flags = sorted.Flags.Any(f => f.Kind == FlagKind.National) ? sorted.Flags : FixCurrent(article.Concat(sorted.Flags).ToList());
        var result = new FlagSearch(place.Name, place.Qid, flags, read, sorted.SubPages);
        if (flags.Count > 0 && loaded != null) Searches[place.Name] = result;
        return result;
    }

    // searches already made this session (a second search for the same country is instant)
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, FlagSearch> Searches = new(StringComparer.OrdinalIgnoreCase);

    // the lineage, or none when Wikidata is slow or down (the pages alone still give the flags)
    private static async Task<Lineage?> LineageAsync(string qid, string name, CancellationToken ct)
    {
        try { return await Lineage.LoadAsync(qid, name, ct); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException
            or TaskCanceledException && !ct.IsCancellationRequested) { return null; }
    }

    /// <summary>
    /// Regions, peoples and separatist or de facto states of a country from Wikidata (per the user: Republika Srpska
    /// under Bosnia, Donetsk and Luhansk under Ukraine, Rojava's administration and the Druze under Syria, Occitania
    /// under France): its first-level divisions (P150) and items in it (P17) that are a de facto regime, a state with
    /// limited recognition, a historical unrecognized state, a disputed territory, a historical region, an autonomous
    /// region, a historical nationality or an ethnoreligious group, with a flag (P41). One query; none when it fails.
    /// </summary>
    public static async Task<List<WikiFlag>> RegionFlagsAsync(string qid, string country, CancellationToken ct = default)
    {
        var q = $@"SELECT ?s (SAMPLE(?l) AS ?label) (SAMPLE(?f) AS ?flag) (SAMPLE(?st) AS ?start) (SAMPLE(?en) AS ?end) WHERE {{
  {{ wd:{qid} wdt:P150 ?s }} UNION
  {{ VALUES ?t {{ wd:Q1179466 wd:Q10711424 wd:Q99541706 wd:Q15239622 wd:Q1620908 wd:Q782614 wd:Q2736168 wd:Q11197007 }} ?s wdt:P17 wd:{qid} ; wdt:P31 ?t }}
  ?s wdt:P41 ?f .
  OPTIONAL {{ ?s wdt:P571 ?st }} OPTIONAL {{ ?s wdt:P576 ?en }}
  ?s rdfs:label ?l FILTER(LANG(?l)=""en"")
}} GROUP BY ?s";
        try
        {
            using var doc = JsonDocument.Parse(await DownloadAsync("https://query.wikidata.org/sparql?format=json&query=" + Uri.EscapeDataString(q), ct));
            var list = new List<WikiFlag>();
            foreach (var b in doc.RootElement.GetProperty("results").GetProperty("bindings").EnumerateArray())
            {
                string V(string k) => b.TryGetProperty(k, out var x) ? x.GetProperty("value").GetString() ?? "" : "";
                var file = Uri.UnescapeDataString(V("flag").Split('/').Last()).Replace('_', ' ');
                if (file.Length == 0 || FlagRules.NotAFlagFile(file)) continue;
                int? Year(string k) => V(k) is { Length: >= 4 } y && int.TryParse(y[..4], out var n) ? n : null;
                // a region's founding year is not its flag's (Kyiv 482): kept only for states of the last century
                var (from, to) = (Year("start") is >= 1900 and var y0 ? y0 : (int?)null, Year("end"));
                list.Add(new WikiFlag(country, file, from, to, to == null, V("label"), V("label"), FlagKind.Subdivision) { Section = "Regions" });
            }
            return list.GroupBy(f => f.FileTitle, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException
            or TaskCanceledException && !ct.IsCancellationRequested) { return []; }
    }

    /// <summary>Names the flags that belonged to another state after it (see OwnerOf).</summary>
    public static List<WikiFlag> AssignOwners(List<WikiFlag> flags, string country, List<string> states) =>
        flags.Select(f => f.Owner.Length == 0 && f.Kind == FlagKind.National && OwnerOf(f, country, states) is { } o ? f with { Owner = o } : f).ToList();

    /// <summary>The province flags on pages like "Flags of regions of Egypt" (shown when province flags are asked for).</summary>
    public static async Task<List<WikiFlag>> SubdivisionFlagsAsync(IEnumerable<string> titles, string country, CancellationToken ct = default)
    {
        var all = new List<WikiFlag>();
        foreach (var t in titles.Take(4))
        {
            var (_, html) = await PageAsync(t, ct);
            if (html == null) continue;
            all.AddRange(Parse(country, html, PageKind.Flag).Where(f => FlagWord.IsMatch(f.FileTitle))
                .Select(f => f with { Kind = FlagKind.Subdivision, Current = f.Current || f.To == null, Owner = "" }));
        }
        return all.GroupBy(f => f.FileTitle, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
    }

    /// <summary>
    /// The flags of the same file found on several pages become one: the "Flag of" page's years first (it is read
    /// with more care), national if any page says so, else political, province, other.
    /// </summary>
    public static List<WikiFlag> MergePages(List<List<WikiFlag>> lists)
    {
        if (lists.Count == 1) return lists[0];
        var all = lists.SelectMany(l => l).ToList();
        var merged = new List<WikiFlag>();
        foreach (var g in all.GroupBy(f => f.FileTitle, StringComparer.OrdinalIgnoreCase))
        {
            var b = g.FirstOrDefault(f => f.AdoptedYears.Length > 0) ?? g.FirstOrDefault(f => f.From != null) ?? g.First();
            var kind = g.Select(f => f.Kind).Min();
            merged.Add(b with
            {
                Kind = kind,
                State = g.Select(f => f.State).FirstOrDefault(x => x.Length > 0) ?? "",
                Section = b.Section.Length > 0 ? b.Section : g.Select(f => f.Section).FirstOrDefault(x => x.Length > 0) ?? "",
                ThumbUrl = b.ThumbUrl ?? g.Select(f => f.ThumbUrl).FirstOrDefault(x => x != null),
            });
        }
        return Newest(merged);
    }

    private static readonly Regex Variant = new(
        @"\((?:state|civil|war)\)|\b(?:state flag|civil flag|war flag|vertical|variant|alternative|alternate|without|ratio|reverse|obverse|unofficial|naval|ensign)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Another form of the main flag (state flag with arms, civil flag, vertical, reverse side).</summary>
    public static bool IsVariant(string fileOrSource) => Variant.IsMatch(fileOrSource);

    /// <summary>
    /// Only today's flag is "to now" (per the user: many old flags said "to now"): an older national flag marked
    /// current ends when the next one began (Afghanistan's 2013 flag: 2013 to 2021). Forms of the same flag (state,
    /// civil) and other states' flags (North and South Korea) keep their own "now".
    /// </summary>
    public static List<WikiFlag> FixCurrent(List<WikiFlag> flags)
    {
        bool Main(WikiFlag f) => f.Kind == FlagKind.National && f.From != null && f.Owner.Length == 0 && !IsVariant(f.FileTitle);
        var mains = flags.Where(Main).ToList();
        var newest = mains.Where(f => f.Current).Select(f => f.From!.Value).DefaultIfEmpty(int.MinValue).Max();
        var list = flags.Select(f =>
        {
            // a form of the flag (state flag, "without eagle") older than today's flag is not today's either
            var oldForm = f.Current && f.Kind == FlagKind.National && f.Owner.Length == 0 && IsVariant(f.FileTitle) && f.From < newest - 2;
            if (!oldForm && (!f.Current || !Main(f) || f.From >= newest)) return f;
            var next = mains.Where(m => m.From > f.From).Select(m => m.From!.Value).DefaultIfEmpty(newest).Min();
            return f with { Current = false, To = next };
        }).ToList();
        return Newest(list);
    }

    /// <summary>What a search turned into: the country (its Wikidata item, English name, years) and the pages to read.</summary>
    public sealed record Place(string Name, string? Qid, List<(string Title, PageKind Kind)> Pages, int? Start = null, int? End = null)
    {
        public string PageTitle => Pages.Count > 0 ? Pages[0].Title : "";
    }

    // name (as found) -> Wikidata item, so the flags and Arabic names come from the same country
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Qids = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Finds the country and its pages whatever was typed (per the user): any letter case ("yugoslavia"), full
    /// names, short names and abbreviations ("EU", "European Union", "USSR", "UK"), Arabic ("مصر"), other spellings,
    /// "flag of ..." typed in front, curly apostrophes. Wikidata's search knows every label and alias; hits are
    /// ranked (exact name, then a country or historical state, then search order). Pages: the item's "flag" articles
    /// (P163), "Flag of X", "List of {Egyptian} flags" (demonyms from Wikidata), "List of flags of X", checked in one
    /// request; when none exist, the country's own article (its infobox flag). Fallbacks: the name title-cased,
    /// then Wikipedia's own search.
    /// </summary>
    public static async Task<Place?> ResolveAsync(string input, CancellationToken ct = default)
    {
        var q = Regex.Replace(input.Replace('’', '\'').Replace('ʼ', '\'').Replace('‘', '\''), @"\s+", " ").Trim();
        q = Regex.Replace(q, @"^(?:the\s+)?(?:national\s+)?flags?\s+of\s+(?:the\s+)?", "", RegexOptions.IgnoreCase).Trim();
        q = Regex.Replace(q, @"^list\s+of\s+|\s+flags$", "", RegexOptions.IgnoreCase).Trim();
        q = Regex.Replace(q, @"^the\s+", "", RegexOptions.IgnoreCase);
        if (q.Length == 0) return null;
        try
        {
            var arabic = Regex.IsMatch(q, @"\p{IsArabic}");
            foreach (var lang in arabic ? new[] { "ar", "en" } : new[] { "en" })
            {
                var url = $"https://www.wikidata.org/w/api.php?action=wbsearchentities&format=json&type=item&limit=10&uselang=en&language={lang}&search=" + Uri.EscapeDataString(q);
                var s = JsonDocument.Parse(Encoding(await DownloadAsync(url, ct)));
                if (!s.RootElement.TryGetProperty("search", out _))
                {
                    // Wikidata said "busy": once more after a moment
                    s.Dispose();
                    await Task.Delay(1500, ct);
                    s = JsonDocument.Parse(Encoding(await DownloadAsync(url, ct)));
                }
                using var sDoc = s;
                var hits = s.RootElement.GetProperty("search").EnumerateArray().ToList();
                var ids = hits.Select(h => h.GetProperty("id").GetString()!).ToList();
                string? Matched(string id) => hits.Where(h => h.GetProperty("id").GetString() == id && h.TryGetProperty("match", out _))
                    .Select(h => h.GetProperty("match").GetProperty("text").GetString()).FirstOrDefault();
                if (ids.Count == 0) continue;
                using var e = JsonDocument.Parse(Encoding(await DownloadAsync(
                    "https://www.wikidata.org/w/api.php?action=wbgetentities&format=json&props=claims|sitelinks|labels&sitefilter=enwiki&languages=en&ids=" + string.Join('|', ids), ct)));
                var ents = e.RootElement.GetProperty("entities");
                // best first: the name typed exactly (label, then alias), a country or historical state before a place
                // of the same name (Georgia the country, not the US state; Rhodesia, not Zimbabwe), then Wikidata's order
                var ranked = new List<(int Score, string Id, JsonElement E)>();
                for (var k = 0; k < ids.Count; k++)
                {
                    if (!ents.TryGetProperty(ids[k], out var en) || !en.TryGetProperty("claims", out var cl)) continue;
                    var hasPage = cl.TryGetProperty("P163", out _);
                    var hasFlag = cl.TryGetProperty("P41", out _);
                    var isState = ClaimIds(en, "P31").Any(StateTypes.Contains);
                    var hit = hits[k];
                    var mtext = hit.TryGetProperty("match", out var m) ? m.GetProperty("text").GetString() ?? "" : "";
                    // "EU" typed in capitals is an abbreviation: "Eu" (a town) is not it
                    var exact = Same(mtext, q) && (!IsAbbrev(q) || mtext == q);
                    // short names are abbreviations as often as labels: an alias counts the same
                    var byLabel = exact && (m.GetProperty("type").GetString() == "label" || q.Length <= 3);
                    if (!hasPage && !hasFlag && !isState && !(byLabel && EnTitle(en) != null)) continue;
                    // "eu", "uk": the one with a flag article, not a town of that name
                    ranked.Add(((byLabel ? 14 : exact ? 6 : 0) + (isState ? 6 : 0) + (hasPage ? (q.Length <= 3 ? 10 : 2) : 0) + (hasFlag ? 1 : 0) - k, ids[k], en));
                }
                foreach (var (_, hitId, hitE) in ranked.OrderByDescending(x => x.Score).Take(3))
                {
                    var name = Label(hitE) ?? q;
                    // "yugoslavia": the flags come from the Socialist Federal Republic's item, the name stays "Yugoslavia"
                    var top = ents.TryGetProperty(ids[0], out var te) ? Label(te) : null;
                    if (top != null && top != name && ShareStem(name, top) && top.Length < name.Length) name = top;
                    // typed a short name the item knows as an alias ("yugoslavia"): use that, written properly; not "EU"
                    else if (!arabic && Matched(hitId) is { } mt && Same(mt, q) && mt != mt.ToUpperInvariant()
                        && mt.Length < name.Length && ShareStem(name, mt)) name = mt;
                    var titles = new List<string>();
                    var flagItems = ClaimIds(hitE, "P163");
                    if (flagItems.Count > 0)
                    {
                        using var fe = JsonDocument.Parse(Encoding(await DownloadAsync(
                            "https://www.wikidata.org/w/api.php?action=wbgetentities&format=json&props=sitelinks&sitefilter=enwiki&ids=" + string.Join('|', flagItems.Take(5)), ct)));
                        titles.AddRange(flagItems.Take(5).Select(f => fe.RootElement.GetProperty("entities").TryGetProperty(f, out var fx) ? EnTitle(fx) : null)
                            .Where(t => t != null)!);
                    }
                    var article = EnTitle(hitE);
                    var a = article ?? name;
                    titles.AddRange(["Flag of " + a, "Flag of the " + a, "Flags of " + a, "Flags of the " + a]);
                    foreach (var dem in Monolingual(hitE, "P1549", "en").Take(3)) titles.Add($"List of {dem} flags");
                    titles.AddRange([$"List of {a} flags", "List of flags of " + a, "List of flags of the " + a]);
                    var found = await ExistingAsync(titles, ct);
                    var flagPage = found.FirstOrDefault(t => !IsListTitle(t));
                    var listPage = found.FirstOrDefault(IsListTitle);
                    var pages = new List<(string, PageKind)>();
                    if (flagPage != null) pages.Add((flagPage, PageKind.Flag));
                    if (listPage != null) pages.Add((listPage, PageKind.List));
                    if (pages.Count == 0 && article != null) pages.Add((article, PageKind.Article));
                    if (pages.Count == 0) continue;
                    Qids[name] = hitId;
                    Qids[q] = hitId;
                    return new Place(name, hitId, pages, ClaimYear(hitE, "P571"), ClaimYear(hitE, "P576"));
                }
                if (ranked.Count > 0) break;
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
        // no Wikidata answer: the page by name, each word capitalised ("yugoslavia" -> "Flag of Yugoslavia")
        var title = System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(q.ToLowerInvariant()).Replace(" Of ", " of ").Replace(" The ", " the ").Replace(" And ", " and ");
        try
        {
            var found = await ExistingAsync(["Flag of " + q, "Flag of " + title, "Flag of the " + title, "List of flags of " + title], ct);
            if (found.Count > 0) return new Place(PageName(found[0]), null, found.Select(t => (t, IsListTitle(t) ? PageKind.List : PageKind.Flag)).ToList());
            // last: Wikipedia's search for "flag of ...", then for the name itself (its article's flag)
            foreach (var (search, flagOnly) in new[] { ("flag of " + q, true), (q, false) })
            {
                using var sr = JsonDocument.Parse(Encoding(await DownloadAsync(
                    "https://en.wikipedia.org/w/api.php?action=query&list=search&format=json&srlimit=5&srsearch=" + Uri.EscapeDataString(search), ct)));
                foreach (var h in sr.RootElement.GetProperty("query").GetProperty("search").EnumerateArray())
                {
                    var t = h.GetProperty("title").GetString()!;
                    var isFlag = Regex.IsMatch(t, @"^(?:National\s+)?Flags?\s+of\s", RegexOptions.IgnoreCase) || IsListTitle(t);
                    if (flagOnly && isFlag) return new Place(PageName(t), null, [(t, IsListTitle(t) ? PageKind.List : PageKind.Flag)]);
                    if (!flagOnly) return new Place(t, null, [(t, PageKind.Article)]);
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
        return null;
    }

    private static bool IsAbbrev(string q) => q.Length is >= 2 and <= 6 && q.All(char.IsUpper);

    private static bool IsListTitle(string t) => t.StartsWith("List of", StringComparison.OrdinalIgnoreCase);

    /// <summary>Which of these Wikipedia pages exist (redirects followed), in the order given; one request.</summary>
    public static async Task<List<string>> ExistingAsync(IEnumerable<string> titles, CancellationToken ct = default)
    {
        var list = titles.Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(50).ToList();
        if (list.Count == 0) return [];
        using var d = JsonDocument.Parse(Encoding(await DownloadAsync(
            "https://en.wikipedia.org/w/api.php?action=query&format=json&formatversion=2&redirects=1&titles=" + Uri.EscapeDataString(string.Join('|', list)), ct)));
        if (!d.RootElement.TryGetProperty("query", out var qr)) return [];
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in new[] { "normalized", "redirects" })
            if (qr.TryGetProperty(key, out var arr))
                foreach (var x in arr.EnumerateArray()) map[x.GetProperty("from").GetString()!] = x.GetProperty("to").GetString()!;
        var exists = new HashSet<string>(StringComparer.Ordinal);
        if (qr.TryGetProperty("pages", out var pages))
            foreach (var pg in pages.EnumerateArray())
                if (!pg.TryGetProperty("missing", out _) && !pg.TryGetProperty("invalid", out _)) exists.Add(pg.GetProperty("title").GetString()!);
        var result = new List<string>();
        foreach (var t in list)
        {
            var f = t;
            for (var i = 0; i < 3 && map.TryGetValue(f, out var to); i++) f = to;
            if (exists.Contains(f) && !result.Contains(f)) result.Add(f);
        }
        return result;
    }

    private static IEnumerable<string> Monolingual(JsonElement ent, string prop, string lang)
    {
        if (!ent.TryGetProperty("claims", out var cl) || !cl.TryGetProperty(prop, out var arr)) yield break;
        foreach (var c in arr.EnumerateArray())
            if (c.GetProperty("mainsnak").TryGetProperty("datavalue", out var dv) && dv.GetProperty("value").TryGetProperty("language", out var l)
                && l.GetString() == lang && dv.GetProperty("value").TryGetProperty("text", out var t))
                yield return t.GetString()!;
    }

    private static int? ClaimYear(JsonElement ent, string prop)
    {
        if (!ent.TryGetProperty("claims", out var cl) || !cl.TryGetProperty(prop, out var arr)) return null;
        foreach (var c in arr.EnumerateArray())
            if (c.GetProperty("mainsnak").TryGetProperty("datavalue", out var dv) && dv.GetProperty("value").TryGetProperty("time", out var t)
                && int.TryParse(t.GetString()!.TrimStart('+').Split('-')[0], out var y)) return y;
        return null;
    }

    /// <summary>The flag in a country's own article (its infobox; the small flags of the states before / after are left out).</summary>
    public static List<WikiFlag> ParseArticle(string country, string html, int? start, int? end)
    {
        var i = html.IndexOf("class=\"infobox", StringComparison.Ordinal);
        if (i < 0) return [];
        var box = html[i..Math.Min(html.Length, i + 20000)];
        var list = new List<WikiFlag>();
        foreach (Match m in Regex.Matches(box, @"<a href=""/wiki/File:(?<f>[^""]+)""[^>]*>\s*(?<img><img[^>]*>)"))
        {
            var file = WebUtility.HtmlDecode(Uri.UnescapeDataString(m.Groups["f"].Value)).Replace('_', ' ');
            var w = Regex.Match(m.Groups["img"].Value, @"\bwidth=""(?<w>\d+)""");
            var u = Regex.Match(m.Groups["img"].Value, @"\bsrc=""(?<u>[^""]+)""");
            if (!w.Success || !u.Success) continue;
            if (int.Parse(w.Groups["w"].Value) < 60 || !FlagWord.IsMatch(file) || NotAFlagFile.IsMatch(file.Replace(' ', '_'))) continue;
            var current = start != null && end == null;
            list.Add(new WikiFlag(country, file, start, end, current, "", "", FlagKind.National)
                { ThumbUrl = "https:" + WebUtility.HtmlDecode(u.Groups["u"].Value), Section = country });
            if (list.Count == 2) break;
        }
        return list;
    }

    // sovereign state, country, historical country, state, state with limited recognition, empire, kingdom, realm,
    // historical unrecognized state, unitary state, federal state, colony, protectorate, mandate
    private static readonly HashSet<string> StateTypes =
        ["Q3624078", "Q6256", "Q3024240", "Q7275", "Q10711424", "Q15634554", "Q48349", "Q417175", "Q1250464", "Q15239622", "Q179164", "Q43702", "Q133156", "Q164142", "Q2177636", "Q1371288", "Q4120211", "Q1335818", "Q1763527", "Q1520223"];

    // "austria hungary" = "Austria–Hungary": case, dashes and apostrophes do not count
    private static bool Same(string a, string b)
    {
        static string N(string x) => Regex.Replace(x.ToLowerInvariant().Replace('’', '\'').Replace('–', ' ').Replace('—', ' ').Replace('-', ' '), @"\s+", " ").Trim();
        return N(a) == N(b);
    }

    private static string PageName(string title) => Regex.Replace(title, @"^(?:National\s+)?[Ff]lags?\s+of\s+(?:the\s+)?", "").Trim();

    private static string? Label(JsonElement ent) =>
        ent.TryGetProperty("labels", out var l) && l.TryGetProperty("en", out var v) ? v.GetProperty("value").GetString() : null;

    private static string? EnTitle(JsonElement ent) =>
        ent.TryGetProperty("sitelinks", out var sl) && sl.TryGetProperty("enwiki", out var w) ? w.GetProperty("title").GetString() : null;

    private static List<string> ClaimIds(JsonElement ent, string prop)
    {
        var list = new List<string>();
        if (!ent.TryGetProperty("claims", out var cl) || !cl.TryGetProperty(prop, out var arr)) return list;
        // preferred statements first
        foreach (var c in arr.EnumerateArray().OrderBy(c => c.TryGetProperty("rank", out var r) && r.GetString() == "preferred" ? 0 : 1))
            if (c.GetProperty("mainsnak").TryGetProperty("datavalue", out var dv) && dv.GetProperty("value").TryGetProperty("id", out var id))
                list.Add(id.GetString()!);
        return list;
    }

    /// <summary>
    /// Adds the flags Wikidata knows that the page does not show (Iraq's page has no 1991-2004 flag), and fills in
    /// years the page left out.
    /// </summary>
    public static List<WikiFlag> Combine(List<WikiFlag> page, List<WikiFlag> data, string? country = null)
    {
        var byFile = page.ToDictionary(f => f.FileTitle, StringComparer.OrdinalIgnoreCase);
        var list = new List<WikiFlag>(page);
        foreach (var d in data)
        {
            if (byFile.TryGetValue(d.FileTitle, out var p))
            {
                var i = list.IndexOf(p);
                if (p.From == null && d.From != null) list[i] = p with { From = d.From, To = d.To, Current = d.Current };
                // the country has ended (Soviet Union 1991): its last flag is not today's
                if (p.Current && !d.Current && d.State.Length == 0 && d.To != null) list[i] = list[i] with { Current = false, To = d.To };
                if (p.State.Length == 0 && d.State.Length > 0) list[i] = list[i] with { State = d.State };
                // today's flag: Wikidata's start year when it is one of the page's "Adopted" years (Germany: 1949)
                if (p.Current && d.Current && d.State.Length == 0 && d.From is { } df && p.AdoptedYears.Contains(df)) list[i] = list[i] with { From = df };
            }
            else if (d.From != null || d.Current)
            {
                list.Add(d);
                byFile[d.FileTitle] = d;
            }
        }
        if (country != null)
        {
            // the states right before this one (Rhodesia for Zimbabwe, the United Arab Republic for Egypt)
            var states = data.Where(d => d.Owner.Length > 0 && !d.Successor).Select(d => d.Owner).Distinct().ToList();
            // the states that came after it (Croatia, Slovenia ... after Yugoslavia)
            var later = data.Where(d => d.Successor).Select(d => d.State).Where(x => x.Length > 0).Distinct().ToList();
            for (var i = 0; i < list.Count; i++)
            {
                var f = list[i];
                if (f.Found != "Wikipedia" || f.Kind != FlagKind.National) continue;
                var named = Regex.Match(f.FileTitle, @"^(?:Flag|Civil flag|State flag|National flag|Flags) of (?:the )?(?<x>[^(.,;]+)");
                var x = (FilePart(f) ?? (named.Success ? named.Groups["x"].Value : "")).Trim();
                if (x.Length == 0 || ShareStem(x, country)) continue;
                // a later state's flag on the page: one of its republics / provinces back then (SR Croatia in Yugoslavia)
                if (later.Any(l => ShareStem(x, l) || ShareStem(l, x))) list[i] = f with { Kind = FlagKind.Subdivision };
                // another country's flag shown for comparison (Bosnia on the European flag's page), not a state before this one
                // (a dynasty's or kingdom's own flag, "Flag of Muhammad Ali" under Egypt, stays)
                else if (!YearRange.IsMatch(f.FileTitle) && !states.Any(st => ShareStem(x, st) || ShareStem(st, x)) && !StateWords.IsMatch(f.State)) list[i] = f with { Kind = FlagKind.Other };
            }
            for (var i = 0; i < list.Count; i++)
                if (list[i].Owner.Length == 0 && list[i].Kind == FlagKind.National && OwnerOf(list[i], country, states) is { } o) list[i] = list[i] with { Owner = o };
        }
        return Newest(list);
    }

    /// <summary>
    /// The state a flag belonged to when it is not this country under another government but a different state
    /// (per the user: Rhodesia's flag found under Zimbabwe is named Rhodesia): its file name or page section names
    /// one of the states right before / after the country, and not the country itself.
    /// </summary>
    public static string? OwnerOf(WikiFlag f, string country, List<string> states)
    {
        var part = FilePart(f);
        if (part != null) return ShareStem(part, country) && !OtherStem(part, country) ? null : part;
        // "Flag of North Korea.svg" under Korea: another state with the country's name in its own
        if (Regex.Match(f.FileTitle, @"^(?:Flag|Flags) of (?:the )?(?<x>(?:North|South|East|West|Northern|Southern|Eastern|Western|Upper|Lower)\s[^(,;.]+?)\s*(?:\.\w+$|\(|\s(?:with|without|in|post)\b)") is { Success: true } nm
            && ShareStem(nm.Groups["x"].Value, country) && OtherStem(nm.Groups["x"].Value, country)) return nm.Groups["x"].Value.Trim();
        // the GDR's flag, its section "East Germany": that state
        if (Regex.IsMatch(f.State, @"^(?:North|South|East|West|Northern|Southern|Eastern|Western)\s\S+$") && OtherStem(f.State, country) && FilePart(f) == null
            && !Regex.IsMatch(f.FileTitle, @"^(?:Flag|Flags) of (?:the )?" + Regex.Escape(country) + @"\b", RegexOptions.IgnoreCase)) return f.State;
        if (f.State.Length > 0 && ShareStem(f.State, country)) return null;
        foreach (var c in new[] { f.State, f.Section })
        {
            if (c.Length == 0 || ShareStem(c, country)) continue;
            var hit = states.FirstOrDefault(st => !ShareStem(st, country) && (ShareStem(c, st) || ShareStem(st, c)));
            if (hit != null) return hit;
        }
        return null;
    }

    /// <summary>
    /// The state a file name gives for this flag: "Flag of Rhodesia (1968–1979)" = Rhodesia; for a picture several
    /// countries used, the one whose years hold the flag's start ("Flag of the United Arab Republic (1958–1971),
    /// Flag of Syria (1980–2024)" is the UAR's in 1958 and Syria's in 1980).
    /// </summary>
    public static string? FilePart(WikiFlag f)
    {
        var parts = Regex.Matches(f.FileTitle, @"(?:Flag|Flags) of (?:the )?(?<x>[^(,;.]+?)\s*\((?<y>[^)]*)\)", RegexOptions.IgnoreCase).ToList();
        if (parts.Count == 0) return null;
        foreach (var m in parts.OrderBy(m => ShareStem(m.Groups["x"].Value, f.Country) && !OtherStem(m.Groups["x"].Value, f.Country) ? 0 : 1))
        {
            var y = YearRange.Match(m.Groups["y"].Value);
            if (!y.Success) continue;
            var a = int.Parse(y.Groups["a"].Value);
            var b = int.TryParse(y.Groups["b"].Value, out var bb) ? bb : a;
            if (f.From == null || f.From >= a - 1 && f.From <= b + 1) return m.Groups["x"].Value.Trim();
        }
        return parts.Count == 1 ? parts[0].Groups["x"].Value.Trim() : null;
    }

    /// <summary>
    /// The name has a word the country's name lacks, so it is another state: "East Germany" for Germany,
    /// "Zimbabwe Rhodesia" for Zimbabwe (but "Kingdom of Egypt" is Egypt).
    /// </summary>
    public static bool OtherStem(string name, string country)
    {
        var mine = country.Split(' ', '-').Where(w => w.Length >= 4).Select(w => w[..4].ToLowerInvariant()).ToHashSet();
        return name.Split(' ', '-', '\'').Where(w => w.Length >= 4 && !Generic.Contains(w) && !NotAName.Contains(w))
            .Any(w => !mine.Contains(w[..4].ToLowerInvariant()));
    }
    private static readonly HashSet<string> NotAName = new(StringComparer.OrdinalIgnoreCase)
        { "Nazi", "Weimar", "Imperial", "Ba'athist", "Baathist", "Ba'ath", "Mandate", "Mandatory", "Provisional", "Government", "Second", "Third", "First", "Fourth", "Fifth", "Federation", "Confederation", "Dominion", "Colony", "Protectorate", "Sultanate", "Emirate", "Principality", "Grand", "Duchy", "Arab", "Kingdom", "Empire", "Imperial", "Royal" };

    /// <summary>"1950–present: Council of Europe" -> "Council of Europe"; "French Mandate flags" -> "French Mandate".</summary>
    public static string CleanState(string s)
    {
        s = Regex.Replace(s, @"^\s*[0-9]{3,4}\s*[–—-]\s*(?:present|[0-9]{3,4})\s*:\s*", "");
        s = Regex.Replace(s, @"\s+(?:flags?|banners?|ensigns?)$", "", RegexOptions.IgnoreCase);
        return s.Trim();
    }

    /// <summary>
    /// The flags Wikidata lists for the country and the states before / after it (two steps: Kingdom of Iraq,
    /// Ba'athist Iraq ...), with the years each flag was used.
    /// </summary>
    public static async Task<List<WikiFlag>> WikidataFlagsAsync(string country, CancellationToken ct = default)
    {
        var qid = await QidAsync(country, ct);
        if (qid == null) return [];
        var q = $@"SELECT ?s ?sLabel ?flag ?start ?end ?sStart ?sEnd ?d WHERE {{
  {{ VALUES ?s {{ wd:{qid} }} BIND(0 AS ?d) }} UNION {{ wd:{qid} wdt:P1365 ?s BIND(1 AS ?d) }} UNION {{ wd:{qid} wdt:P1365/wdt:P1365 ?s BIND(2 AS ?d) }}
  UNION {{ wd:{qid} wdt:P1366 ?s BIND(-1 AS ?d) }} UNION {{ ?s wdt:P1366 wd:{qid} BIND(1 AS ?d) }} UNION {{ ?s wdt:P1366/wdt:P1366 wd:{qid} BIND(2 AS ?d) }}
  UNION {{ ?s wdt:P1365 wd:{qid} BIND(-1 AS ?d) }} UNION {{ wd:{qid} wdt:P1366/wdt:P1366 ?s BIND(-2 AS ?d) }}
  ?s p:P41 ?st . ?st ps:P41 ?flag .
  OPTIONAL {{ ?st pq:P580 ?start }} OPTIONAL {{ ?st pq:P582 ?end }}
  OPTIONAL {{ ?s wdt:P571 ?sStart }} OPTIONAL {{ ?s wdt:P576 ?sEnd }}
  SERVICE wikibase:label {{ bd:serviceParam wikibase:language ""en"". }}
}} LIMIT 400";
        using var r = JsonDocument.Parse(Encoding(await DownloadAsync("https://query.wikidata.org/sparql?format=json&query=" + Uri.EscapeDataString(q), ct)));
        var list = new List<WikiFlag>();
        static int? Year(JsonElement b, string k) =>
            b.TryGetProperty(k, out var v) && int.TryParse(v.GetProperty("value").GetString()!.TrimStart('+', '-').Split('-')[0], out var y) ? y : null;
        var rows = r.RootElement.GetProperty("results").GetProperty("bindings").EnumerateArray().ToList();
        // when the country began (its own start year)
        var start0 = rows.Where(b => b.GetProperty("s").GetProperty("value").GetString()!.EndsWith("/" + qid, StringComparison.Ordinal))
            .Select(b => Year(b, "sStart")).FirstOrDefault(y => y != null);
        foreach (var b in rows)
        {
            var s2 = b.GetProperty("s").GetProperty("value").GetString()!;
            var label = b.TryGetProperty("sLabel", out var l) ? l.GetProperty("value").GetString() ?? "" : "";
            if (label.Length > 0 && !Regex.IsMatch(label, @"^Q[0-9]+$")) Qids.TryAdd(label, s2.Split('/').Last());
            var file = Uri.UnescapeDataString(b.GetProperty("flag").GetProperty("value").GetString()!.Split('/').Last()).Replace('_', ' ');
            var self = s2.EndsWith("/" + qid, StringComparison.Ordinal);
            int? from = Year(b, "start"), to = Year(b, "end");
            if (from == null && !self) { from = Year(b, "sStart"); to ??= Year(b, "sEnd"); }
            if (to == null && !self) to = Year(b, "sEnd");
            // the country itself has ended (Soviet Union 1991): its last flag ended then
            if (self && to == null && Year(b, "sEnd") is { } se) to = se;
            if (FileYears(file, country) is { Success: true } fy)
            {
                from = int.Parse(fy.Groups["a"].Value);
                to = int.TryParse(fy.Groups["b"].Value, out var fb) ? fb : null;
            }
            var current = to == null && self && from != null;
            if (to == null && !current && from == null) continue;
            if (NotAFlagFile.IsMatch(file.Replace(' ', '_'))) continue;
            // a state that lived next to this one and was taken in later (interwar Latvia and the Soviet Union) is not
            // one of its flags: a state before this one ends about when this one starts
            // (East Germany, with the country's name in its own, stays)
            if (!self && !ShareStem(label, country) && Year(b, "sEnd") is { } stEnd && start0 != null && stEnd > start0 + 5) continue;
            // a state long before this one (the Abbasids before the Ottomans) is history, not one of its flags
            if (!self && to != null && start0 != null && to < start0 - 10) continue;
            var named = Regex.Match(file, @"^(?:Flag|Flags) of (?:the )?(?<x>[^(]+)");
            var depth = b.TryGetProperty("d", out var dv) && int.TryParse(dv.GetProperty("value").GetString(), out var dd) ? dd : 2;
            var same = self || ShareStem(label, country) && !OtherStem(label, country) || named.Success && ShareStem(named.Groups["x"].Value, country) && !OtherStem(named.Groups["x"].Value, country);
            // a state right before / after this one counts as one of its flags, named after that state (Rhodesia)
            var successor = depth < 0;
            var kind = same || depth == 1 ? FlagKind.National : FlagKind.Other;
            if (SubdivisionWords.IsMatch(label) && !same) kind = FlagKind.Subdivision;
            if (OtherWords.IsMatch(file)) kind = FlagKind.Other;
            var owner = !same && Regex.IsMatch(label, @"^Q[0-9]+$") == false ? label : "";
            list.Add(new WikiFlag(country, file, from, to, current, self ? "" : label, "", kind) { Found = "Wikidata", Section = self ? "" : label, Owner = owner, Successor = successor && !same });
        }
        // one row per picture: the one with the most years
        return list.GroupBy(f => f.FileTitle, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(f => f.Current ? 1 : 0).ThenByDescending(f => (f.From != null ? 1 : 0) + (f.To != null || f.Current ? 1 : 0))
                .ThenBy(f => f.From ?? int.MaxValue).First()).ToList();
    }

    /// <summary>The flags on one page, by its exact title ("Union Jack", "Flags of the Ottoman Empire").</summary>
    public static async Task<List<WikiFlag>> FetchPageAsync(string title, string country, CancellationToken ct = default)
    {
        var (_, html) = await PageAsync(title, ct);
        return html == null ? [] : Parse(country, html);
    }

    /// <summary>Reads the flags out of the page's HTML, in page order, then newest first.</summary>
    public static List<WikiFlag> Parse(string country, string html) => Parse(country, html, PageKind.Flag);

    /// <summary>
    /// As above, for a "Flag of" page or a "List of ... flags" page (there each section says what its flags are);
    /// links gets the "Main article" links under national and province sections.
    /// </summary>
    public static List<WikiFlag> Parse(string country, string html, PageKind page, List<(FlagKind Kind, string Title)>? links = null)
    {
        var isList = page == PageKind.List;
        // the page as a list of headings, "Main article" notes and file links, in order
        var tokens = Regex.Matches(html, @"<h(?<lv>[2-4])[^>]*>(?<h>.*?)</h\k<lv>>|<div[^>]*class=""hatnote[^""]*""[^>]*>(?<hn>.*?)</div>|<a href=""/wiki/File:(?<f>[^""]+)""", RegexOptions.Singleline);
        var flags = new List<WikiFlag>();
        var heading = "";
        var h2 = "";
        var skipping = isList; // a list page's lead has no flags of its own
        var h2Skip = false;
        FlagKind? secKind = null;
        var flagLinks = new List<(int Index, string File, string Heading, FlagKind? Section)>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Groups["h"].Success)
            {
                var text = Text(t.Groups["h"].Value);
                if (text == "Contents") continue;
                if (t.Groups["lv"].Value == "2") { h2Skip = SkipSection.IsMatch(text); skipping = h2Skip; h2 = text; }
                else skipping = h2Skip || SkipSection.IsMatch(text);
                heading = text;
                if (isList) secKind = t.Groups["lv"].Value == "2" ? ListKind(text) ?? FlagKind.National : ListKind(text) ?? ListKind(h2) ?? FlagKind.National;
                continue;
            }
            if (t.Groups["hn"].Success)
            {
                if (skipping || links == null) continue;
                var kindHere = isList ? secKind : SubdivisionWords.IsMatch(heading) ? FlagKind.Subdivision : null;
                if (kindHere is FlagKind.Subdivision or FlagKind.National)
                    foreach (Match l in Regex.Matches(t.Groups["hn"].Value, @"href=""/wiki/(?<t>[^""#:]+)"""))
                        links.Add((kindHere.Value, WebUtility.HtmlDecode(Uri.UnescapeDataString(l.Groups["t"].Value)).Replace('_', ' ')));
                continue;
            }
            if (skipping) continue;
            var file = WebUtility.HtmlDecode(Uri.UnescapeDataString(t.Groups["f"].Value)).Replace('_', ' ');
            if (NotAFlagFile.IsMatch(file.Replace(' ', '_'))) continue;
            flagLinks.Add((i, file, heading, secKind));
        }
        for (var k = 0; k < flagLinks.Count; k++)
        {
            var (i, file, head, listKind) = flagLinks[k];
            // the caption: everything up to the next flag (the small vexillology icons belong to this one)
            var start = tokens[i].Index + tokens[i].Length;
            var end = k + 1 < flagLinks.Count ? tokens[flagLinks[k + 1].Index].Index : Math.Min(html.Length, start + 20000);
            var close = html.IndexOf('>', start);
            if (close >= 0 && close < end) start = close + 1;
            var raw = html[start..Math.Min(end, start + 30000)];
            var titles = string.Join(" ", Regex.Matches(raw, @"title=""([^""]*)""").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value))
                .Where(x => !x.StartsWith("Design used", StringComparison.Ordinal) && !x.StartsWith("Normal or", StringComparison.Ordinal) && !x.StartsWith("Reverse side", StringComparison.Ordinal)));
            var caption = Text(raw);
            if (caption.Length > 1500) caption = caption[..1500];
            var all = caption + " " + titles;

            int? from = null, to = null;
            int[] adopted = [];
            var current = false;
            var m = YearRange.Match(all);
            var fileYears = FileYears(file, country);
            var headYears = YearRange.Match(head);
            var pick = fileYears.Success ? fileYears : m.Success ? m : headYears.Success ? headYears : null;
            if (pick != null)
            {
                from = int.Parse(pick.Groups["a"].Value);
                if (int.TryParse(pick.Groups["b"].Value, out var b)) to = b; else current = true;
                // the file's years can be a reused design; the caption's own years win when they are later
                if (fileYears.Success && m.Success && int.TryParse(m.Groups["a"].Value, out var ca) && ca > from && (to == null || ca <= to + 5))
                {
                    from = ca;
                    if (int.TryParse(m.Groups["b"].Value, out var cb)) to = cb;
                }
            }
            else if (Since.Match(all) is { Success: true } s)
            {
                from = int.Parse(s.Groups["a"].Value);
                current = head.Length == 0 || Regex.IsMatch(all, @"present|today|current", RegexOptions.IgnoreCase);
            }
            if (head.Length == 0 && to == null) current = true; // the box at the top shows today's flags
            if (head.Length == 0 && Regex.IsMatch(FirstWords(caption, 12), @"\bUse\b") && !caption.Contains("Relinquished", StringComparison.Ordinal))
            { current = true; to = null; }
            if (head.Length == 0 && Regex.Match(caption, @"\bRelinquished\b\D{0,30}?(?<y>1[5-9]\d\d|20\d\d)") is { Success: true } rel)
            { current = false; to = int.Parse(rel.Groups["y"].Value); }  // an infobox ("Use: civil and state flag"): today's flag, whatever older years its Adopted line lists
            if (head.Length == 0 && current && Regex.Match(caption, @"\bAdopted\b(?<a>.*?)(?:\bDesign\b|\bRelinquished\b|\bDesigned by\b|$)") is { Success: true } ad)
            {
                // "Adopted 1705-1922, 1991, 11 December 1993": today's version is the last one
                var ys = Regex.Matches(ad.Groups["a"].Value, @"(?<![\d-])(1[5-9]\d\d|20\d\d)(?![\d-])").Select(x => int.Parse(x.Value)).Where(x => x <= DateTime.Now.Year).ToList();
                if (ys.Count > 0) { from = ys.Max(); to = null; adopted = ys.ToArray(); }
            }
            else if (from == null && Regex.Match(file, @"\((?<a>1[5-9]\d\d|20\d\d)\s*[-–]\s*\)") is { Success: true } open)
            {
                from = int.Parse(open.Groups["a"].Value); current = true; // "Flag of Syria (2025-)"
            }
            // "Flag of Korea (1884).svg": one year in the name, the year it was made
            if (from == null && Regex.Match(file, @"\((?:c\.\s*)?(?<y>1[5-9]\d\d|20\d\d)(?:[,)]| )") is { Success: true } one) from = int.Parse(one.Groups["y"].Value);
            if (from != null && to != null && to < from) (from, to) = (to, from);

            var fileWords = file.Replace(" of ", " ");
            var lead = FirstWords(caption, 14);
            FlagKind kind;
            if (!FlagWord.IsMatch(file)) kind = FlagKind.Other;                              // photos, drawings
            else if (SubdivisionWords.IsMatch(fileWords) && !file.Contains(country, StringComparison.OrdinalIgnoreCase)) kind = FlagKind.Subdivision;
            else if (OtherWords.IsMatch(file)) kind = FlagKind.Other;                       // naval ensign, president, ...
            else if (SubdivisionWords.IsMatch(head)) kind = FlagKind.Subdivision;
            else if (OtherWords.IsMatch(head) && !StateWords.IsMatch(head)) kind = FlagKind.Other;
            else if (lead.StartsWith("Use ", StringComparison.Ordinal))                    // the boxes at the top: "Use Civil and state flag"
                kind = Regex.IsMatch(lead, @"national flag|state flag|civil flag|civil and state", RegexOptions.IgnoreCase) ? FlagKind.National : FlagKind.Other;
            else kind = FlagKind.National;
            // a list page: the section says what the flag is; in the national / historical part the file name can
            // still say ensign, standard, governorate ...
            if (listKind is { } lk && (lk != FlagKind.National || kind == FlagKind.National)) kind = lk;

            // "Flag of Egypt" shown on Iraq's page (same design): another country's flag, unless its own years are in the name
            var other = Regex.Match(file, @"^(?:Flag|Civil flag|State flag|National flag|Flags) of (?:the )?(?<x>[^(.,]+)");
            if (kind == FlagKind.National && other.Success && !ShareStem(other.Groups["x"].Value, country) && !YearRange.IsMatch(caption) && !YearRange.IsMatch(file) && !Regex.IsMatch(file, @"\b1[5-9]\d\d|\b20\d\d"))
                kind = FlagKind.Other;

            // the state that used it: "Kingdom of Egypt (1922–1953)" or "Ba'athist Syria" from the heading,
            // or "Flag of the Kingdom of Egypt" in the caption
            var state = "";
            var headName = Regex.Replace(head, @"\s*[\(\[].*$|\s+[–—-]\s+.*$", "").Trim();
            if ((StateWords.IsMatch(headName) || ShareStem(headName, country)) && headName.Length < 70 && !headName.Equals(country, StringComparison.OrdinalIgnoreCase)) state = headName;
            else if (FlagOf.Match(all) is { Success: true } fo && StateWords.IsMatch(fo.Groups["s"].Value)) state = fo.Groups["s"].Value.Trim();
            var thumb = Regex.Match(raw, @"<img[^>]+src=""(?<u>//upload\.wikimedia\.org/[^""]+|//thumb\.wikimedia\.org/[^""]+)""");
            flags.Add(new WikiFlag(country, file, from, to, current, state, caption.Trim(), kind)
            {
                FromTopBox = head.Length == 0, AdoptedYears = adopted, Section = head,
                ThumbUrl = thumb.Success ? "https:" + WebUtility.HtmlDecode(thumb.Groups["u"].Value) : null,
            });
        }
        // a picture shown more than once (top box and history part): one flag, with the years / state that were found
        var merged = new List<WikiFlag>();
        foreach (var g in flags.GroupBy(f => f.FileTitle, StringComparer.OrdinalIgnoreCase))
        {
            // the history part counts more than the design / colour tables
            var hist = g.OrderBy(f => DesignPart.IsMatch(f.Section) ? 1 : 0).ToList();
            var withYears = g.FirstOrDefault(f => f.AdoptedYears.Length > 0) ?? hist.FirstOrDefault(f => f.From != null && !f.FromTopBox) ?? g.FirstOrDefault(f => f.From != null) ?? g.First();
            var kind = g.Select(f => f.Kind).Min();
            var state = CleanState(hist.Select(f => f.State).FirstOrDefault(x => x.Length > 0) ?? "");
            var section = hist.Select(f => f.Section).FirstOrDefault(x => x.Length > 0 && !DesignPart.IsMatch(x)) ?? "";
            merged.Add(withYears with { Kind = kind, State = state, Section = section, Current = g.Any(f => f.Current) && (withYears.To == null || withYears.To >= DateTime.Now.Year - 1) });
        }
        // a flag shown only in a design table gets the history section its years fall in
        // (Syria 1963-1972 and 1972-1980: "Ba'athist Syria (1963–2024)")
        var periods = Regex.Matches(html, @"<h[2-4][^>]*>(?<h>.*?)</h[2-4]>").Select(m => Text(m.Groups["h"].Value))
            .Select(h => (Head: h, Y: YearRange.Match(h))).Where(x => x.Y.Success && !DesignPart.IsMatch(x.Head))
            .Select(x => (x.Head, A: int.Parse(x.Y.Groups["a"].Value), B: int.TryParse(x.Y.Groups["b"].Value, out var b) ? b : DateTime.Now.Year)).ToList();
        for (var i = 0; i < merged.Count; i++)
        {
            var f = merged[i];
            if (f.From is not { } y || f.FromTopBox && f.Current) continue;
            var own = YearRange.Match(f.Section);
            if (own.Success && int.Parse(own.Groups["a"].Value) <= y && (int.TryParse(own.Groups["b"].Value, out var ob) ? ob : DateTime.Now.Year) >= y) continue;
            var fit = periods.Where(p => p.A <= y && p.B >= y).OrderBy(p => p.B - p.A).FirstOrDefault();
            if (fit.Head == null) continue;
            var name = Regex.Replace(fit.Head, @"\s*[\(\[].*$|\s+[–—-]\s+.*$", "").Trim();
            var st = (StateWords.IsMatch(name) || ShareStem(name, country)) && name.Length < 70 && !name.Equals(country, StringComparison.OrdinalIgnoreCase) ? name : f.State;
            merged[i] = f with { Section = fit.Head, State = CleanState(st) };
        }

        // today's flag: of the years in "Adopted", the first one after the previous flag ended
        // (Germany 1919 / 1949 / 1990 after a flag that ended in 1945: 1949; Russia after the 1991-1993 flag: 1993)
        for (var i = 0; i < merged.Count; i++)
        {
            var f = merged[i];
            if (f.AdoptedYears.Length < 2) continue;
            var lastEnd = merged.Where(o => o != f && o.Kind == FlagKind.National && o.To != null && o.To <= DateTime.Now.Year).Select(o => o.To!.Value).DefaultIfEmpty(int.MinValue).Max();
            var pick = f.AdoptedYears.Where(y => y >= lastEnd).DefaultIfEmpty(f.AdoptedYears.Max()).Min();
            merged[i] = f with { From = pick };
        }
        flags = merged;
        return Newest(flags);
    }

    /// <summary>Newest first (per the user); today's flags on top; flags with no years at the end, in page order.</summary>
    public static List<WikiFlag> Newest(List<WikiFlag> flags)
    {
        return flags.Select((f, i) => (f, i))
            .OrderByDescending(x => x.f.Current && x.f.From != null ? 1 : 0)
            .ThenByDescending(x => x.f.From ?? int.MinValue)
            .ThenBy(x => x.i)
            .Select(x => x.f).ToList();
    }

    private static readonly Regex ListPolitical = new(@"\b(politic|part(y|ies)|rebel|movement|opposition|insurgen|militia|separatis|independence|revolution|reunification|unification|resistance|nationalis|islamis|jihad|faction)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ListSubdivision = new(@"\b(governorates?|provinces?|regions?|states and|federal states|subdivisions?|municipal|cities|city|towns?|districts?|count(y|ies)|oblasts?|krais?|prefectures?|cantons?|territories|departments of|emirates of|first-level|second-level|administrative|autonomous|voivodeships?|states?$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ListOther = new(@"\b(standards?|royal|monarchs?|imperial family|military|army|navy|naval|air force|defen[cs]e|armed|marine|coast guard|government|governmental|departments?|ministr|corporat|compan|law enforcement|police|customs|olympic|sports?|religio|ethnic|tribal|loya jirga|majlis|offices?|house flags?|yachts?|ensigns?|jacks?|presiden|leaders?|diplomatic|organi[sz]ations?|universit|schools?|audit|police|border|intelligence|security|guards?|other uses|miscellaneous|commercial|merchant|civil service|parliament|assembly|courts?)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ListNational = new(@"\b(national|historical|history|historic|current|state flags?|civil|flags? of|former|colonial)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>What a "List of ... flags" section holds (null: say nothing, the section above decides).</summary>
    public static FlagKind? ListKind(string heading)
    {
        if (ListPolitical.IsMatch(heading)) return FlagKind.Political;
        if (ListOther.IsMatch(heading)) return FlagKind.Other;
        if (ListSubdivision.IsMatch(heading)) return FlagKind.Subdivision;
        if (ListNational.IsMatch(heading)) return FlagKind.National;
        return null;
    }

    private static readonly Regex DesignPart = new(@"^(design|colou?rs?|colou?r scheme|construction|specifications?|symbolism|gallery)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex FlagWord = new(@"flag|flagge|drapeau|bandera|bandeira|bandiera|vlag|ensign|banner|standard|pavillon|bayra|sancak|знам|флаг|σημαία", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// The years in a file name; for a picture used by several countries ("Flag of the United Arab Republic (1958–1971),
    /// Flag of Syria (1980–2024)") the years next to this country's name.
    /// </summary>
    public static Match FileYears(string file, string country)
    {
        var parts = Regex.Matches(file, @"(?:Flag|Flags) of (?:the )?(?<x>[^(]+)\((?<y>[^)]*)\)").ToList();
        foreach (var part in parts.OrderBy(p => p.Groups["x"].Value.Trim().Equals(country, StringComparison.OrdinalIgnoreCase) ? 0 : 1))
            if (ShareStem(part.Groups["x"].Value, country) && YearRange.Match(part.Groups["y"].Value) is { Success: true } ym) return ym;
        return YearRange.Match(file);
    }

    /// <summary>Same country by the start of its words: "German Confederation" and Germany, "Iraqi" and Iraq.</summary>
    public static bool ShareStem(string a, string country)
    {
        var stems = country.Split(' ', '-').Where(w => w.Length >= 4 && !Generic.Contains(w)).Select(w => w[..Math.Min(4, w.Length)]).ToList();
        if (stems.Count == 0) return a.Contains(country, StringComparison.OrdinalIgnoreCase);
        return stems.All(st => a.Contains(st, StringComparison.OrdinalIgnoreCase));
    }
    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
        { "Kingdom", "Republic", "Empire", "State", "States", "Free", "Democratic", "People's", "United", "Union", "Islamic", "Federal", "Socialist", "Unity", "with", "from", "under" };

    private static string FirstWords(string s, int n) => string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(n));

    private static string Text(string html) =>
        Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html, @"<sup[^>]*>.*?</sup>|<style[^>]*>.*?</style>", " ", RegexOptions.Singleline), "<[^>]+>", " ")), @"\s+", " ").Trim();

    private static async Task<(string? Title, string? Html)> PageAsync(string title, CancellationToken ct)
    {
        var url = "https://en.wikipedia.org/w/api.php?action=parse&prop=text&format=json&formatversion=2&redirects=1&disableeditsection=1&disablelimitreport=1&disabletoc=1&page="
            + Uri.EscapeDataString(title);
        for (var attempt = 0; ; attempt++)
        {
            HttpResponseMessage resp;
            try { resp = await GetPacedAsync(url, ct); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                // a page that does not come is skipped (the others still give their flags)
                if (attempt < 1) continue;
                return (null, null);
            }
            using var _ = resp;
            if ((int)resp.StatusCode == 429 && attempt < 1) { await Task.Delay(Clamp(resp.Headers.RetryAfter?.Delta, 5), ct); continue; }
            if (!resp.IsSuccessStatusCode) return (null, null);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (!doc.RootElement.TryGetProperty("parse", out var p)) return (null, null);
            return (p.GetProperty("title").GetString(), p.GetProperty("text").GetString());
        }
    }

    /// <summary>
    /// Least time between two requests to Wikimedia (it answers "too many requests" after about ten quick ones).
    /// The bulk download sets it to about 2 s.
    /// </summary>
    public static TimeSpan MinInterval { get; set; } = TimeSpan.FromMilliseconds(400);

    /// <summary>
    /// The user's email or website, sent with each request when set. Wikimedia allows programs that say who to contact
    /// 200 requests a minute, others only 10 (https://www.mediawiki.org/wiki/Wikimedia_APIs/Rate_limits).
    /// </summary>
    public static string? Contact { get; set; }

    private static string UserAgent => string.IsNullOrWhiteSpace(Contact)
        ? "Midad/1.0 (desktop map editor)"
        : $"Midad/1.0 (desktop map editor; {Contact.Trim()})";
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DateTime _last = DateTime.MinValue;

    private static async Task<HttpResponseMessage> GetPacedAsync(string url, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var wait = _last + MinInterval - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            _last = DateTime.UtcNow;
        }
        finally { Gate.Release(); }
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd(UserAgent);
        req.Headers.Accept.ParseAdd("*/*"); // Wikimedia refuses requests that have no Accept header
        return await Http.SendAsync(req, ct);
    }

    // Retry-After, at most 15 s (no endless waiting)
    private static TimeSpan Clamp(TimeSpan? retryAfter, int fallbackSeconds)
    {
        var w = retryAfter ?? TimeSpan.FromSeconds(fallbackSeconds);
        return w > TimeSpan.FromSeconds(15) ? TimeSpan.FromSeconds(15) : w < TimeSpan.Zero ? TimeSpan.Zero : w;
    }

    /// <summary>A flag picture at this width; the original file when it is smaller than that.</summary>
    public static async Task<byte[]> PictureAsync(WikiFlag f, int width, CancellationToken ct = default)
    {
        try { return await DownloadAsync(f.Url(width), ct); }
        catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.NotFound)
        {
            return await DownloadAsync(f.OriginalUrl, ct);
        }
    }

    /// <summary>Downloads a picture (Commons draws SVG flags as PNG at this width), retrying once when asked to slow down.</summary>
    public static async Task<byte[]> DownloadAsync(string url, CancellationToken ct = default)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var resp = await GetPacedAsync(url, ct);
            if ((int)resp.StatusCode == 429 && attempt < 2)
            {
                await Task.Delay(Clamp(resp.Headers.RetryAfter?.Delta, 5 + attempt * 5), ct);
                continue;
            }
            resp.EnsureSuccessStatusCode();
            return await resp.Content.ReadAsByteArrayAsync(ct);
        }
    }

    // ---------------- Arabic names (Wikidata) ----------------

    /// <summary>English label, Arabic label and initials-type acronyms of the best Wikidata match for a name.</summary>
    public static async Task<(string En, string Ar, string[] Acronyms)> NamesAsync(string name, CancellationToken ct = default)
    {
        try
        {
            var id = await QidAsync(name, ct);
            if (id == null) return (name, "", []);
            var url2 = $"https://www.wikidata.org/w/api.php?action=wbgetentities&format=json&props=labels|aliases&languages=en|ar&ids={id}";
            using var e = JsonDocument.Parse(Encoding(await DownloadAsync(url2, ct)));
            var ent = e.RootElement.GetProperty("entities").GetProperty(id!);
            string Label(string lang) => ent.TryGetProperty("labels", out var l) && l.TryGetProperty(lang, out var v) ? v.GetProperty("value").GetString() ?? "" : "";
            var aliases = ent.TryGetProperty("aliases", out var al) && al.TryGetProperty("en", out var en)
                ? en.EnumerateArray().Select(a => a.GetProperty("value").GetString() ?? "").ToArray() : [];
            // an acronym only when it is the initials of one of the names (USSR, not the country code EG)
            var initials = aliases.Append(Label("en")).Where(a => a.Contains(' '))
                .Select(a => string.Concat(a.Split(' ', '-').Where(w => w.Length > 0 && char.IsUpper(w[0])).Select(w => w[0]))).ToHashSet();
            return (Label("en"), Label("ar"), aliases.Where(a => Regex.IsMatch(a, "^[A-Z]{2,6}$") && initials.Contains(a)).ToArray());
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException) { return (name, "", []); }
    }

    /// <summary>The Wikidata item for a name: the one the search found, else Wikidata's best match.</summary>
    public static async Task<string?> QidAsync(string name, CancellationToken ct = default)
    {
        if (Qids.TryGetValue(name, out var q)) return q;
        // the item called exactly that (Rhodesia, not Zimbabwe, which has "Rhodesia" as an old name), else the first
        var lang = Regex.IsMatch(name, @"\p{IsArabic}") ? "ar" : "en";
        var url = $"https://www.wikidata.org/w/api.php?action=wbsearchentities&format=json&language={lang}&uselang=en&type=item&limit=7&search=" + Uri.EscapeDataString(name);
        using var s = JsonDocument.Parse(Encoding(await DownloadAsync(url, ct)));
        if (!s.RootElement.TryGetProperty("search", out var arr)) return null;
        var hits = arr.EnumerateArray().ToList();
        if (hits.Count == 0) return null;
        bool Exact(JsonElement h, string type) => h.TryGetProperty("match", out var m) && m.GetProperty("type").GetString() == type && Same(m.GetProperty("text").GetString() ?? "", name);
        var hit = hits.FirstOrDefault(h => Exact(h, "label"));
        if (hit.ValueKind != JsonValueKind.Object) hit = hits.FirstOrDefault(h => Exact(h, "alias"));
        if (hit.ValueKind != JsonValueKind.Object) hit = hits[0];
        return Qids[name] = hit.GetProperty("id").GetString()!;
    }

    private static string Encoding(byte[] b) => System.Text.Encoding.UTF8.GetString(b);
}
