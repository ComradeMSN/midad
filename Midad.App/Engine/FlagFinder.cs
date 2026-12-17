using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using SkiaSharp;

namespace Midad.Engine;

/// <summary>One way to name a nation on the map: its everyday name, its official state name, or an acronym.</summary>
public sealed record FlagName(string Kind, string En, string Ar);

/// <summary>A flag found on the web for a country (and year).</summary>
public sealed record FlagCandidate(
    string Qid, string Label, string LabelAr, string FileTitle, int? From, int? To, double Score, IReadOnlyList<FlagName> Names)
{
    /// <summary>The flag picture on Wikimedia Commons, drawn at this width (SVG flags come back as PNG).</summary>
    public string Url(int width) => $"https://commons.wikimedia.org/wiki/Special:FilePath/{Uri.EscapeDataString(FileTitle)}?width={width}";

    public string Years => (From, To) switch
    {
        (null, null) => "",
        ({ } f, null) => $"{f} onwards",
        (null, { } t) => $"until {t}",
        ({ } f, { } t) => $"{f} to {t}",
    };
}

/// <summary>
/// Finds the flag a country used in a given year (per the user: type the country, Enter, the year, Enter).
/// Source: Wikidata, which lists every state with its flags and the years each flag was used, and its
/// historical predecessors and successors (Egypt 1950 finds the Kingdom of Egypt). The pictures are on
/// Wikimedia Commons, the same files Google shows for "flag of ... 1950".
/// </summary>
public static class FlagFinder
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        // Wikimedia asks every program to name itself
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Midad/1.0 (desktop map editor)");
        return h;
    }

    // words that mark a sports team, a province, a people ... rather than a state
    private static readonly Regex NotAState = new(
        @"\b(national|team|olympics|oblast|province|region|district|county|governorate|department|municipality|people|men's|women's|under-\d+|city|town|village|club|party|army|navy|corruption|language|dialect)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex OfficialEn = new(
        @"\b(kingdom|republic|union|empire|reich|state|federation|commonwealth|duchy|principality|sultanate|emirate|caliphate|khedivate|khanate|confederation|dominion|mandate|protectorate|realm|tsardom|shogunate)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex OfficialAr = new(
        @"^(ال)?(جمهورية|مملكة|المملكة|اتحاد|إمبراطورية|دولة|سلطنة|إمارة|خلافة|خديوية|الدولة|الإمبراطورية|الجمهورية|الاتحاد|السلطنة|الإمارة)",
        RegexOptions.Compiled);

    private static readonly Regex Acronym = new(@"^[A-Z]{2,6}$", RegexOptions.Compiled);
    private static readonly Regex FileYears = new(@"(\d{3,4})\s*(?:-|–|—|to)\s*(\d{3,4}|present)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Flags for a country name (English, as typed) and optional year, best first.</summary>
    public static async Task<List<FlagCandidate>> SearchAsync(string name, int? year, CancellationToken ct = default)
    {
        name = name.Trim();
        if (name.Length == 0) return [];
        var seeds = await FindSeedsAsync(name, ct);
        if (seeds.Count == 0) return [];

        // the states, their predecessors and successors (two steps), with every flag and its years
        var yearFilter = year is { } y
            ? $"FILTER(!BOUND(?start) || YEAR(?start) <= {y}) FILTER(!BOUND(?end) || YEAR(?end) >= {y}) " +
              $"FILTER(!BOUND(?fs) || YEAR(?fs) <= {y}) FILTER(!BOUND(?fe) || YEAR(?fe) >= {y})"
            : "";
        var q = $$"""
            SELECT DISTINCT ?s ?en ?flag ?fs ?fe ?start ?end WHERE {
              { VALUES ?s { {{string.Join(' ', seeds.Select(s => "wd:" + s))}} } }
              UNION
              { VALUES ?seed { {{string.Join(' ', seeds.Select(s => "wd:" + s))}} } ?seed wdt:P1365|wdt:P1366 ?s }
              UNION
              { VALUES ?seed { {{string.Join(' ', seeds.Take(3).Select(s => "wd:" + s))}} }
                ?seed (wdt:P1365|wdt:P1366)/(wdt:P1365|wdt:P1366) ?s }
              ?s p:P41 ?fst . ?fst ps:P41 ?flag .
              OPTIONAL { ?fst pq:P580 ?fs } OPTIONAL { ?fst pq:P582 ?fe }
              OPTIONAL { ?s wdt:P571 ?start } OPTIONAL { ?s wdt:P576 ?end }
              OPTIONAL { ?s rdfs:label ?en FILTER(lang(?en) = "en") }
              {{yearFilter}}
            } LIMIT 800
            """;
        var rows = await SparqlAsync(q, ct);

        // score every (state, flag) by its English name, years and file name; names in full only for the best few
        var scored = new List<(Dictionary<string, string> Row, double Score)>();
        foreach (var r in rows)
        {
            var qid = Qid(r["s"]);
            var label = r.GetValueOrDefault("en") ?? "";
            var file = FileOf(r);
            int? fs = YearOf(r.GetValueOrDefault("fs")), fe = YearOf(r.GetValueOrDefault("fe"));
            int? st = YearOf(r.GetValueOrDefault("start")), en = YearOf(r.GetValueOrDefault("end"));
            var score = 0.0;
            var seedRank = seeds.IndexOf(qid);
            if (seedRank >= 0) score += 3 - seedRank * 0.15;
            if (label.Equals(name, StringComparison.OrdinalIgnoreCase)) score += 4;
            else if (label.Contains(name, StringComparison.OrdinalIgnoreCase)) score += 2.5;
            if (NotAState.IsMatch(label)) score -= 8;
            if (fs != null || fe != null) score += year != null ? 3 : 0;
            if (year == null && fe == null) score += 2; // no year: today's flag
            if (year != null && st != null && en != null) score += 1;
            var m = FileYears.Match(file);
            if (m.Success && year != null)
            {
                var a = int.Parse(m.Groups[1].Value);
                var b = int.TryParse(m.Groups[2].Value, out var bb) ? bb : 9999;
                score += a <= year && year <= b ? 2 : -4;
            }
            else if (m.Success && year == null && !m.Groups[2].Value.Equals("present", StringComparison.OrdinalIgnoreCase)) score -= 2;
            if (file.StartsWith("Flag of", StringComparison.OrdinalIgnoreCase)) score += 0.5;
            scored.Add((r, score));
        }
        var byFile = scored.GroupBy(x => FileOf(x.Row)).ToDictionary(g => g.Key, g => g.Select(x => Qid(x.Row["s"])).Distinct().ToList());
        var best = scored.GroupBy(x => FileOf(x.Row)).Select(g => g.MaxBy(x => x.Score)).OrderByDescending(x => x.Score).Take(8).ToList();
        var states = best.SelectMany(b => byFile[FileOf(b.Row)].Take(4)).Concat(seeds).Distinct().Take(60).ToList();
        var names = await NamesAsync(states, ct);

        // the everyday name: the first search hit called exactly what the user typed
        var common = seeds.FirstOrDefault(s => names.TryGetValue(s, out var n) && n.En.Equals(name, StringComparison.OrdinalIgnoreCase))
                     ?? seeds.FirstOrDefault(s => names.TryGetValue(s, out var n) && n.Matches(name)) ?? seeds[0];
        var commonNames = names.GetValueOrDefault(common) ?? new Names();
        var shortEn = commonNames.Matches(name) && commonNames.En.Length > 0 ? commonNames.En : Title(name);
        var shortAr = commonNames.Ar;

        return best.Select(b =>
        {
            var r = b.Row;
            var qid = Qid(r["s"]);
            var n = names.GetValueOrDefault(qid) ?? new Names { En = r.GetValueOrDefault("en") ?? "" };
            int? fs = YearOf(r.GetValueOrDefault("fs")), fe = YearOf(r.GetValueOrDefault("fe"));
            int? st = YearOf(r.GetValueOrDefault("start")), en = YearOf(r.GetValueOrDefault("end"));
            return new FlagCandidate(qid, n.En.Length > 0 ? n.En : qid, n.Ar, FileOf(r), fs ?? st, fe ?? en, b.Score,
                NameOptions(shortEn, shortAr, n, commonNames,
                    byFile[FileOf(r)].Where(x => x != qid && names.ContainsKey(x)).Select(x => names[x]).ToList()));
        }).ToList();
    }

    private static string FileOf(Dictionary<string, string> r) => Uri.UnescapeDataString(r["flag"][(r["flag"].LastIndexOf('/') + 1)..]);

    /// <summary>The flag picture, drawn at this width, with see-through margins trimmed.</summary>
    public static async Task<SKBitmap?> DownloadAsync(FlagCandidate c, int width = 1200, CancellationToken ct = default)
    {
        var bytes = await Http.GetByteArrayAsync(c.Url(width), ct);
        using var raw = SKBitmap.Decode(bytes);
        return raw == null ? null : FlagLibrary.TrimMargins(raw);
    }

    /// <summary>A small picture for the list of results.</summary>
    public static async Task<byte[]?> PreviewAsync(FlagCandidate c, CancellationToken ct = default)
    {
        try { return await Http.GetByteArrayAsync(c.Url(160), ct); }
        catch (Exception) when (!ct.IsCancellationRequested) { return null; }
    }

    // ---------------- names ----------------

    private sealed class Names
    {
        public string En = "", Ar = "";
        public List<string> AliasEn = [], AliasAr = [];
        public string OfficialEn = "", OfficialAr = "", ShortEn = "";
        public bool Matches(string typed) =>
            En.Equals(typed, StringComparison.OrdinalIgnoreCase) || AliasEn.Any(a => a.Equals(typed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Name choices for the picked state (per the user: the country name, the official state name, an acronym;
    /// suggest more than one when there are): English and Arabic side by side.
    /// </summary>
    private static List<FlagName> NameOptions(string shortEn, string shortAr, Names state, Names common, IReadOnlyList<Names> sameFlag)
    {
        var list = new List<FlagName> { new("Country name", shortEn, shortAr) };
        var isCommon = ReferenceEquals(state, common);
        // official names: the state's official name, the historical state that used this flag (Kingdom of Egypt),
        // then official-sounding aliases (Union of Soviet Socialist Republics, German Reich)
        var offEn = new List<string>();
        void AddEn(string v) { if (v.Length > 0 && !v.StartsWith("the ", StringComparison.OrdinalIgnoreCase) && !NotAState.IsMatch(v)
                                   && !offEn.Contains(v, StringComparer.OrdinalIgnoreCase) && !v.Equals(shortEn, StringComparison.OrdinalIgnoreCase)) offEn.Add(v); }
        foreach (var n in sameFlag.Prepend(state))
        {
            if (OfficialEn.IsMatch(n.En)) AddEn(n.En);
            if (n.OfficialEn.Length > 0 && (n != common || isCommon)) AddEn(n.OfficialEn);
        }
        foreach (var a in state.AliasEn.Where(a => OfficialEn.IsMatch(a)).OrderBy(a => a.Length)) AddEn(a);
        string ArFor(string en)
        {
            foreach (var n in sameFlag.Prepend(state))
                if (n.En.Equals(en, StringComparison.OrdinalIgnoreCase) && n.Ar.Length > 0) return n.Ar;
            var st = state.OfficialAr.Length > 0 ? state.OfficialAr
                : OfficialAr.IsMatch(state.Ar) ? state.Ar
                : state.AliasAr.Where(a => OfficialAr.IsMatch(a)).OrderByDescending(a => a.Length).FirstOrDefault() ?? "";
            return st.Length > 0 ? st : state.Ar.Length > 0 ? state.Ar : shortAr;
        }
        foreach (var en in offEn.Take(3)) list.Add(new("Official state name", en, ArFor(en)));
        if (state.En.Length > 0 && !NotAState.IsMatch(state.En) && list.All(x => !x.En.Equals(state.En, StringComparison.OrdinalIgnoreCase)))
            list.Add(new("State name", state.En, state.Ar.Length > 0 ? state.Ar : shortAr));
        // an acronym only when it is made of the initials of one of the state's names (USSR, not CCCP or FRG)
        var fullNames = list.Select(x => x.En).Concat(state.AliasEn).ToList();
        var acr = new[] { state.ShortEn }.Concat(state.AliasEn)
            .Where(a => Acronym.IsMatch(a) && fullNames.Any(f => Initials(f) == a))
            .OrderByDescending(a => a.Length).FirstOrDefault();
        if (acr != null) list.Add(new("Acronym", acr, list.Count > 1 ? list[1].Ar : shortAr));
        return list;
    }

    private static readonly HashSet<string> SmallWords = ["of", "the", "and", "for", "de"];
    private static string Initials(string s) =>
        string.Concat(s.Split(' ', '-').Where(w => w.Length > 0 && !SmallWords.Contains(w.ToLowerInvariant())).Select(w => char.ToUpperInvariant(w[0])));

    private static async Task<Dictionary<string, Names>> NamesAsync(List<string> qids, CancellationToken ct)
    {
        var result = new Dictionary<string, Names>();
        foreach (var chunk in qids.Chunk(60))
        {
            var q = $$"""
                SELECT ?s ?k ?v WHERE {
                  VALUES ?s { {{string.Join(' ', chunk.Select(s => "wd:" + s))}} }
                  { ?s rdfs:label ?v BIND("l" AS ?k) } UNION { ?s skos:altLabel ?v BIND("a" AS ?k) }
                  UNION { ?s wdt:P1448 ?v BIND("o" AS ?k) } UNION { ?s wdt:P1813 ?v BIND("s" AS ?k) }
                  FILTER(lang(?v) IN ("en", "ar"))
                }
                """;
            foreach (var r in await SparqlAsync(q, ct))
            {
                var qid = Qid(r["s"]);
                if (!result.TryGetValue(qid, out var n)) result[qid] = n = new Names();
                var v = r["v"];
                var ar = r.GetValueOrDefault("v@lang") == "ar";
                switch (r["k"])
                {
                    case "l": if (ar) n.Ar = v; else n.En = v; break;
                    case "a": (ar ? n.AliasAr : n.AliasEn).Add(v); break;
                    case "o": if (ar) n.OfficialAr = v; else n.OfficialEn = v; break;
                    case "s": if (!ar) n.ShortEn = v; break;
                }
            }
        }
        return result;
    }

    // ---------------- web ----------------

    /// <summary>States whose name contains what was typed and that have a flag: full-text search plus the exact-name lookup.</summary>
    private static async Task<List<string>> FindSeedsAsync(string name, CancellationToken ct)
    {
        var ids = new List<string>();
        JsonElement exact = default;
        try
        {
            exact = await GetJsonAsync("https://www.wikidata.org/w/api.php?action=wbsearchentities&format=json&language=en&type=item&limit=5&search="
                                       + Uri.EscapeDataString(name), ct);
        }
        catch (HttpRequestException) { } // the full-text search below is enough on its own
        if (exact.ValueKind == JsonValueKind.Object && exact.TryGetProperty("search", out var found))
            foreach (var e in found.EnumerateArray())
                if (e.TryGetProperty("id", out var id)) ids.Add(id.GetString()!);
        var full = await GetJsonAsync("https://www.wikidata.org/w/api.php?action=query&list=search&format=json&srlimit=12&srsearch="
                                      + Uri.EscapeDataString(name + " haswbstatement:P41 haswbstatement:P571"), ct);
        var hits = full.TryGetProperty("query", out var qr) && qr.TryGetProperty("search", out var sr)
            ? sr.EnumerateArray().Select(e => e.GetProperty("title").GetString()!).ToList()
            : [];
        // the hits with a flag go first; the exact-name lookup comes in after the first one
        var seeds = new List<string>();
        if (hits.Count > 0) seeds.Add(hits[0]);
        seeds.AddRange(ids.Take(2));
        seeds.AddRange(hits.Skip(1));
        seeds.AddRange(ids.Skip(2));
        return seeds.Distinct().Take(10).ToList();
    }

    private static async Task<JsonElement> GetJsonAsync(string url, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var resp = await Http.GetAsync(url, ct);
            if ((int)resp.StatusCode == 429 && attempt == 0) { await Task.Delay(TimeSpan.FromSeconds(3), ct); continue; }
            resp.EnsureSuccessStatusCode();
            return JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct)).RootElement;
        }
    }

    private static async Task<List<Dictionary<string, string>>> SparqlAsync(string query, CancellationToken ct, bool retry = true)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://query.wikidata.org/sparql")
        {
            Content = new FormUrlEncodedContent([new("query", query)]),
        };
        req.Headers.Accept.ParseAdd("application/sparql-results+json");
        using var resp = await Http.SendAsync(req, ct);
        if ((int)resp.StatusCode == 429 && retry)
        {
            // Wikidata asks to slow down: wait as long as it says (at most 10 s), once
            var wait = resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(3);
            await Task.Delay(wait > TimeSpan.FromSeconds(10) ? TimeSpan.FromSeconds(10) : wait, ct);
            return await SparqlAsync(query, ct, false);
        }
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var list = new List<Dictionary<string, string>>();
        foreach (var b in doc.RootElement.GetProperty("results").GetProperty("bindings").EnumerateArray())
        {
            var row = new Dictionary<string, string>();
            foreach (var p in b.EnumerateObject())
            {
                row[p.Name] = p.Value.GetProperty("value").GetString() ?? "";
                if (p.Value.TryGetProperty("xml:lang", out var lang)) row[p.Name + "@lang"] = lang.GetString() ?? "";
            }
            list.Add(row);
        }
        return list;
    }

    private static string Qid(string uri) => uri[(uri.LastIndexOf('/') + 1)..];

    private static int? YearOf(string? iso)
    {
        if (string.IsNullOrEmpty(iso)) return null;
        var neg = iso.StartsWith('-');
        var digits = new string(iso.TrimStart('-', '+').TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var y) ? (neg ? -y : y) : null;
    }

    private static string Title(string s) => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.ToLowerInvariant());
}
