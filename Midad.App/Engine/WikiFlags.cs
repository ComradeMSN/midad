using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Midad.Engine;

/// <summary>What a flag is used for: the country's own flag, a province / city flag, or another (ensign, standard, ...).</summary>
public enum FlagKind { National, Subdivision, Other }

/// <summary>One flag from the chronological list on Wikipedia's "Flag of ..." page.</summary>
public sealed record WikiFlag(string Country, string FileTitle, int? From, int? To, bool Current, string State, string Caption, FlagKind Kind)
{
    /// <summary>Found in the box at the top of the page (today's flags), not in the history part.</summary>
    public bool FromTopBox { get; init; }
    /// <summary>The page section it was shown in ("Ba'athist Syria (1963–2024)"); searched like a name.</summary>
    public string Section { get; init; } = "";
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

    /// <summary>"1922 to 1953", "1984 to now", "" when unknown.</summary>
    public string Period => Format(From, To, Current);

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
        return new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
    }

    // icons and pictures on the page that are not flags
    private static readonly Regex NotAFlagFile = new(
        @"^(FIAV|IFIS|Symbol_|Commons-logo|Question_book|Wiki|Edit-clear|Ambox|Portal|Crystal|Nuvola|Text_document|Folder_Hexagonal|Increase|Decrease|Steady|Red_pog|Blue_pog|Flag_map|Lock-|OOjs|Padlock|Merge|Speakerlink|Sound|Loudspeaker|Gnome|P_vip|Searchtool|Disambig|Information)|construction|dimensions|_sheet|Hanging|_vertical|\(vertical\)|Proposed|proposal|Draft|Coat_of_arms|Emblem_of|_COA|Seal_of|logo|_map|Locator|orthographic|\.(jpe?g|gif|tif|webm|ogg|ogv|mp3)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // parts of the page that hold no flag history
    private static readonly Regex SkipSection = new(
        @"^(see also|references|notes|sources|further reading|external links|bibliography|citations|proposed|proposals|proposed designs|flag[- ]flying days|protocol|vertical flags|usage|display|in popular culture|gallery of proposals|etiquette|legal|law)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SubdivisionWords = new(
        @"\b(governorates?|provinces?|provincial|regions?|regional|oblasts?|krais?|districts?|count(y|ies)|prefectures?|cantons?|municipal(ity|ities)?|cit(y|ies)|towns?|departments?|voivodeships?|eyalets?|vilayets?|sanjaks?|beyliks?|states and territories|federal states|subdivisions?|administrative|autonomous|emirates of|islands?|colonies)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex OtherWords = new(
        @"\b(ensign|naval|navy|war flag|merchant|jack|pennant|standard|president(ial)?|prime minister|royal|king's|queen's|monarch|sultan's|emir's|military|army|air force|armed forces|police|guard|ethnic|minority|minorities|party|movement|olympic|sports?|team|unofficial|variant|banner|governor|ministry|customs|pilot|yacht|commission|resistance|rebels?|insurgen\w*|front|liberation|revolution flag|people's flag)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex YearRange = new(
        @"(?<a>\b1[0-9]{3}|\b20[0-9]{2})\s*(?:–|—|-|−|to|until)\s*(?:(?:[0-9]{1,2}\s+)?(?:[A-Z][a-z]+\s+)?(?:[0-9]{1,2},?\s+)?)?(?<b>1[0-9]{3}\b|20[0-9]{2}\b|present|today|now|current)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Since = new(@"\b(?:since|adopted|from|introduced|in use since)\b[^.;]{0,40}?\b(?<a>1[0-9]{3}|20[0-9]{2})\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex FlagOf = new(@"\b(?:flag|ensign|banner)\s+of\s+(?:the\s+)?(?<s>[A-Z][^()\[\],;.]{2,60}?)(?=\s*(?:\(|,|;|\.|\band\b|\bused\b|\bduring\b|\bfrom\b|\bwith\b|$))", RegexOptions.Compiled);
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
        country = country.Trim();
        var (title, html) = await PageAsync("Flag of " + country, ct);
        if (html == null) (title, html) = await PageAsync("Flag of the " + country, ct);
        if (html == null) return (country, []);
        var name = Regex.Replace(title!, @"^(?:National\s+)?[Ff]lags?\s+of\s+(?:the\s+)?", "").Trim();
        var flags = Parse(name, html);
        if (withWikidata)
            try { flags = Combine(flags, await WikidataFlagsAsync(name, ct)); }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException) { }
        return (name, flags);
    }

    /// <summary>
    /// Adds the flags Wikidata knows that the page does not show (Iraq's page has no 1991-2004 flag), and fills in
    /// years the page left out.
    /// </summary>
    public static List<WikiFlag> Combine(List<WikiFlag> page, List<WikiFlag> data)
    {
        var byFile = page.ToDictionary(f => f.FileTitle, StringComparer.OrdinalIgnoreCase);
        var list = new List<WikiFlag>(page);
        foreach (var d in data)
        {
            if (byFile.TryGetValue(d.FileTitle, out var p))
            {
                var i = list.IndexOf(p);
                if (p.From == null && d.From != null) list[i] = p with { From = d.From, To = d.To, Current = d.Current };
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
        return Newest(list);
    }

    /// <summary>
    /// The flags Wikidata lists for the country and the states before / after it (two steps: Kingdom of Iraq,
    /// Ba'athist Iraq ...), with the years each flag was used.
    /// </summary>
    public static async Task<List<WikiFlag>> WikidataFlagsAsync(string country, CancellationToken ct = default)
    {
        var url = "https://www.wikidata.org/w/api.php?action=wbsearchentities&format=json&language=en&type=item&limit=1&search=" + Uri.EscapeDataString(country);
        using var s = JsonDocument.Parse(Encoding(await DownloadAsync(url, ct)));
        var hit = s.RootElement.GetProperty("search").EnumerateArray().FirstOrDefault();
        if (hit.ValueKind != JsonValueKind.Object) return [];
        var qid = hit.GetProperty("id").GetString();
        var q = $@"SELECT ?s ?sLabel ?flag ?start ?end ?sStart ?sEnd WHERE {{
  {{ VALUES ?s {{ wd:{qid} }} }} UNION {{ wd:{qid} wdt:P1365 ?s }} UNION {{ wd:{qid} wdt:P1365/wdt:P1365 ?s }} UNION {{ wd:{qid} wdt:P1366 ?s }}
  UNION {{ ?s wdt:P1366 wd:{qid} }} UNION {{ ?s wdt:P1366/wdt:P1366 wd:{qid} }} UNION {{ ?s wdt:P1365 wd:{qid} }}
  ?s p:P41 ?st . ?st ps:P41 ?flag .
  OPTIONAL {{ ?st pq:P580 ?start }} OPTIONAL {{ ?st pq:P582 ?end }}
  OPTIONAL {{ ?s wdt:P571 ?sStart }} OPTIONAL {{ ?s wdt:P576 ?sEnd }}
  SERVICE wikibase:label {{ bd:serviceParam wikibase:language ""en"". }}
}} LIMIT 400";
        using var r = JsonDocument.Parse(Encoding(await DownloadAsync("https://query.wikidata.org/sparql?format=json&query=" + Uri.EscapeDataString(q), ct)));
        var list = new List<WikiFlag>();
        static int? Year(JsonElement b, string k) =>
            b.TryGetProperty(k, out var v) && int.TryParse(v.GetProperty("value").GetString()!.TrimStart('+', '-').Split('-')[0], out var y) ? y : null;
        foreach (var b in r.RootElement.GetProperty("results").GetProperty("bindings").EnumerateArray())
        {
            var s2 = b.GetProperty("s").GetProperty("value").GetString()!;
            var label = b.TryGetProperty("sLabel", out var l) ? l.GetProperty("value").GetString() ?? "" : "";
            var file = Uri.UnescapeDataString(b.GetProperty("flag").GetProperty("value").GetString()!.Split('/').Last()).Replace('_', ' ');
            var self = s2.EndsWith("/" + qid, StringComparison.Ordinal);
            int? from = Year(b, "start"), to = Year(b, "end");
            if (from == null && !self) { from = Year(b, "sStart"); to ??= Year(b, "sEnd"); }
            if (to == null && !self) to = Year(b, "sEnd");
            if (FileYears(file, country) is { Success: true } fy)
            {
                from = int.Parse(fy.Groups["a"].Value);
                to = int.TryParse(fy.Groups["b"].Value, out var fb) ? fb : null;
            }
            var current = to == null && self && from != null;
            if (to == null && !current && from == null) continue;
            var named = Regex.Match(file, @"^(?:Flag|Flags) of (?:the )?(?<x>[^(]+)");
            var kind = self || ShareStem(label, country) || named.Success && ShareStem(named.Groups["x"].Value, country) ? FlagKind.National : FlagKind.Other;
            if (OtherWords.IsMatch(file)) kind = FlagKind.Other;
            list.Add(new WikiFlag(country, file, from, to, current, self ? "" : label, "", kind) { Found = "Wikidata", Section = self ? "" : label });
        }
        // one row per picture: the one with the most years
        return list.GroupBy(f => f.FileTitle, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(f => (f.From != null ? 1 : 0) + (f.To != null || f.Current ? 1 : 0)).First()).ToList();
    }

    /// <summary>The flags on one page, by its exact title ("Union Jack", "Flags of the Ottoman Empire").</summary>
    public static async Task<List<WikiFlag>> FetchPageAsync(string title, string country, CancellationToken ct = default)
    {
        var (_, html) = await PageAsync(title, ct);
        return html == null ? [] : Parse(country, html);
    }

    /// <summary>Reads the flags out of the page's HTML, in page order, then newest first.</summary>
    public static List<WikiFlag> Parse(string country, string html)
    {
        // the page as a list of headings and file links, in order
        var tokens = Regex.Matches(html, @"<h(?<lv>[2-4])[^>]*>(?<h>.*?)</h\k<lv>>|<a href=""/wiki/File:(?<f>[^""]+)""");
        var flags = new List<WikiFlag>();
        var heading = "";
        var skipping = false;
        var h2Skip = false;
        var flagLinks = new List<(int Index, string File, string Heading)>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Groups["h"].Success)
            {
                var text = Text(t.Groups["h"].Value);
                if (t.Groups["lv"].Value == "2") { h2Skip = SkipSection.IsMatch(text); skipping = h2Skip; }
                else skipping = h2Skip || SkipSection.IsMatch(text);
                heading = text;
                continue;
            }
            if (skipping) continue;
            var file = WebUtility.HtmlDecode(Uri.UnescapeDataString(t.Groups["f"].Value)).Replace('_', ' ');
            if (NotAFlagFile.IsMatch(file.Replace(' ', '_'))) continue;
            flagLinks.Add((i, file, heading));
        }
        for (var k = 0; k < flagLinks.Count; k++)
        {
            var (i, file, head) = flagLinks[k];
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
            var kind = g.Any(f => f.Kind == FlagKind.National) ? FlagKind.National : g.First().Kind;
            var state = hist.Select(f => f.State).FirstOrDefault(x => x.Length > 0) ?? "";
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
            merged[i] = f with { Section = fit.Head, State = st };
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
        { "Kingdom", "Republic", "Empire", "State", "States", "Free", "Democratic", "People's", "United", "Union", "Islamic", "Federal", "Socialist" };

    private static string FirstWords(string s, int n) => string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(n));

    private static string Text(string html) =>
        Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html, @"<sup[^>]*>.*?</sup>|<style[^>]*>.*?</style>", " ", RegexOptions.Singleline), "<[^>]+>", " ")), @"\s+", " ").Trim();

    private static async Task<(string? Title, string? Html)> PageAsync(string title, CancellationToken ct)
    {
        var url = "https://en.wikipedia.org/w/api.php?action=parse&prop=text&format=json&formatversion=2&redirects=1&page=" + Uri.EscapeDataString(title);
        for (var attempt = 0; ; attempt++)
        {
            using var resp = await GetPacedAsync(url, ct);
            if ((int)resp.StatusCode == 429 && attempt < 5) { await Task.Delay(resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5 + attempt * 10), ct); continue; }
            resp.EnsureSuccessStatusCode();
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
            if ((int)resp.StatusCode == 429 && attempt < 5)
            {
                var wait = resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5 + attempt * 10);
                await Task.Delay(wait > TimeSpan.FromSeconds(60) ? TimeSpan.FromSeconds(60) : wait, ct);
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
            var url = "https://www.wikidata.org/w/api.php?action=wbsearchentities&format=json&language=en&type=item&limit=1&search=" + Uri.EscapeDataString(name);
            using var s = JsonDocument.Parse(Encoding(await DownloadAsync(url, ct)));
            var hit = s.RootElement.GetProperty("search").EnumerateArray().FirstOrDefault();
            if (hit.ValueKind != JsonValueKind.Object) return (name, "", []);
            var id = hit.GetProperty("id").GetString();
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

    private static string Encoding(byte[] b) => System.Text.Encoding.UTF8.GetString(b);
}
