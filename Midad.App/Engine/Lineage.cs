using System.Text.Json;
using System.Text.RegularExpressions;

namespace Midad.Engine;

/// <summary>A state in a country's past, as Wikidata knows it (Kingdom of Egypt, United Arab Republic, Rhodesia ...).</summary>
public sealed record PastState(string Qid, string Label, string Arabic, string[] Aliases, int? Start, int? End, int Depth, string Types)
{
    public string[] Demonyms { get; init; } = [];
    /// <summary>The states it was reached through (the country itself for a direct predecessor).</summary>
    public string[] Parents { get; init; } = [];
    public List<(string File, int? From, int? To)> Flags { get; init; } = new();
}

/// <summary>
/// The searched country and the states it grew out of (Wikidata "replaces" / "follows", up to three steps), checked:
/// occupation zones, provinces, periods and neighbours that lived beside it (Prussia inside the German Reich, the
/// All-Palestine Government beside the Kingdom of Egypt) are left out. Used to tell the country's own flags from other
/// states' flags on its pages, to name a flag after the state that used it (per the user: Rhodesia, not Zimbabwe), and
/// for the Arabic names.
/// </summary>
public sealed class Lineage
{
    public PastState Self { get; }
    public List<PastState> States { get; private set; }
    // states left out only because they lived beside the country's own (they may still be confirmed by its flag page)
    private readonly List<PastState> _beside = new();
    /// <summary>Alternative word sets that name the country: {egypt}, {egyptian}.</summary>
    public List<string[]> CountryWords { get; } = new();
    private readonly HashSet<string> _selfNames = new();
    // the country's old names that are also listed as countries (Persia for Iran, Siam for Thailand): the country,
    // unless a state before it has that name of its own (Rhodesia for Zimbabwe)
    private readonly HashSet<string> _oldNames = new();

    public Lineage(PastState self, IEnumerable<PastState> states)
    {
        Self = self;
        void AddWords(string name)
        {
            var w = FlagRules.NameWords(name);
            if (w.Length == 0) w = FlagRules.Norm(name).Split(' ').Where(x => x is not ("of" or "the" or "and")).ToArray();
            if (w.Length > 0 && !CountryWords.Any(c => c.SequenceEqual(w))) CountryWords.Add(w);
        }
        AddWords(self.Label);
        foreach (var d in self.Demonyms) AddWords(d);
        _selfNames.Add(FlagRules.Norm(self.Label));
        // the country's other names, but not old names of other states ("Rhodesia" is an alias of Zimbabwe)
        foreach (var a in self.Aliases)
            if (Regex.IsMatch(a, "^[A-Z]{2,6}$") || IsSameName(a)) _selfNames.Add(FlagRules.Norm(a));
            else if (FlagRules.Countries.Contains(FlagRules.Norm(a))) _oldNames.Add(FlagRules.Norm(a));
        All = states.ToList();
        States = Keep(All).ToList();
    }

    /// <summary>The country alone, with no Wikidata: its name is all there is.</summary>
    public static Lineage Bare(string name) => new(new PastState("", name, "", [], null, null, 0, ""), []);

    /// <summary>The name says the country and nothing else ("Kingdom of Egypt", "Arab Republic of Egypt", "Ba'athist Syria").</summary>
    public bool IsSameName(string name)
    {
        var w = FlagRules.NameWords(name);
        if (w.Length == 0) return _selfNames.Contains(FlagRules.Norm(name));
        foreach (var set in CountryWords)
            if (set.All(c => w.Any(x => FlagRules.SameWord(x, c))) && w.All(x => set.Any(c => FlagRules.SameWord(x, c)) || FlagRules.RulerWords.Contains(x)))
                return true;
        return false;
    }

    /// <summary>
    /// The name holds the country's name ("East Germany", "Egyptian Eyalet"). Extra = words the country's name lacks
    /// (east); noun = the country's name itself is there (Germany), not only its adjective (German New Guinea).
    /// </summary>
    public bool HoldsCountry(string name, out string[] extra, out bool noun)
    {
        extra = [];
        noun = false;
        var w = FlagRules.NameWords(name);
        if (w.Length == 0) return _selfNames.Contains(FlagRules.Norm(name));
        foreach (var set in CountryWords)
        {
            if (!set.All(c => w.Any(x => FlagRules.SameWord(x, c)))) continue;
            extra = w.Where(x => !set.Any(c => FlagRules.SameWord(x, c)) && !FlagRules.RulerWords.Contains(x)).ToArray();
            noun = CountryWords[0].All(c => w.Contains(c));
            return true;
        }
        return false;
    }

    public bool HoldsCountry(string name, out bool other)
    {
        var r = HoldsCountry(name, out string[] extra, out _);
        other = extra.Length > 0;
        return r;
    }

    // words of a part of a country or of an occupation, not of a country: "Soviet occupation zone of Germany",
    // "Autonomous Administration of North and East Syria", "Iraqi Kurdistan Region"
    private static readonly Regex PartWords = new(
        @"\b(zones?|occupation|occupied|autonomous|administration|administrative|regions?|regional|provinces?|provincial|governorates?|cantons?|districts?|count(y|ies)|municipal\w*|cit(y|ies)|oblasts?|prefectures?|departments?|sectors?|enclaves?|exclaves?|commissariat|reichskommissariat|generalgouvernement|gau)\b",
        RegexOptions.IgnoreCase);
    private static readonly HashSet<string> Directions = new(StringComparer.OrdinalIgnoreCase)
        { "upper", "lower", "central", "inner", "outer", "middle" };
    private static bool IsDirection(string w) => Directions.Contains(w) || Regex.IsMatch(w, "^(north|south)?(east|west)?(ern)?$", RegexOptions.IgnoreCase) && w.Length >= 4;
    private static readonly string[] CountryNouns = FlagRules.Countries.Where(c => !c.Contains(' ')).ToArray();

    // another country's people in front of the country's name: a colony or an occupation ("Dutch Brazil", "French
    // Algeria", "Anglo-Egyptian Sudan", "Russian Poland"), not the country
    private static readonly HashSet<string> ForeignAdjectives = new(StringComparer.OrdinalIgnoreCase)
    {
        "dutch", "french", "british", "english", "portuguese", "spanish", "italian", "german", "japanese", "ottoman", "turkish", "russian",
        "belgian", "danish", "swedish", "american", "austrian", "prussian", "chinese", "egyptian", "anglo", "persian", "greek", "venetian",
        "genoese", "polish", "hungarian", "mexican", "brazilian", "argentine", "chilean", "peruvian", "indian", "siamese", "thai", "korean",
        "mongol", "mongolian", "roman", "byzantine", "omani", "norwegian", "swiss", "australian", "canadian",
    };

    /// <summary>A colony or an occupied country by its name: "Dutch Brazil", "French Algeria", "Russian Poland".</summary>
    public bool IsColonyName(string name) =>
        StateOf(name) == null && HoldsCountry(name, out string[] extra, out var noun) && noun && !extra.Any(IsDirection) && ForeignRuler(name);

    // a foreign people's word that is not the country's own ("Dutch" in "Dutch Brazil"; not "German" in "German Empire")
    private bool ForeignRuler(string name) =>
        FlagRules.NameWords(name).Any(w => ForeignAdjectives.Contains(w) && !CountryWords.Any(set => set.Any(c => FlagRules.SameWord(w, c))));

    // the words of the states' names ("Qajar", "Hashemite"): a name made of these and the country's is the country
    private HashSet<string>? _labelWords;
    private HashSet<string> LabelWords => _labelWords ??= States.Append(Self).Where(s => s != null)
        .SelectMany(s => s!.Aliases.Append(s.Label)).SelectMany(FlagRules.NameWords).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A past state by its name or another name of it: the same name, a name holding its full name ("United Arab
    /// Republic – Egyptian-Syrian Union"), or the same telling words ("Safavid dynasty" is "Safavid Iran").
    /// </summary>
    public PastState? StateOf(string name)
    {
        var n = FlagRules.Norm(FlagRules.NoYears(name));
        if (n.Length < 3) return null;
        foreach (var s in States)
            if (FlagRules.Norm(s.Label) == n) return s;
        // another country's own name ("United Kingdom", "Great Britain") is that country, not a state before this one
        // that Wikidata also calls so (the United Kingdom of Great Britain and Ireland under Australia)
        if (FlagRules.IsCurrentCountry(n)) return null;
        foreach (var s in States)
            if (s.Aliases.Any(a => FlagRules.Norm(a) == n)) return s;
        foreach (var s in States.OrderByDescending(s => s.Label.Length))
        {
            var l = FlagRules.Norm(s.Label);
            if (l.Length >= 6 && l.Contains(' ') && Regex.IsMatch(n, @"(^|\s)" + Regex.Escape(l) + @"($|\s)")) return s;
        }
        var core = Core(name);
        if (core.Length == 0) return null;
        foreach (var s in States)
            if (new[] { s.Label }.Concat(s.Aliases).Any(l => Core(l) is { Length: > 0 } c && c.Order().SequenceEqual(core.Order()))) return s;
        return null;
    }

    // the words that tell a state apart, without the country's own name: "Safavid Iran" gives safavid
    private string[] Core(string name) =>
        FlagRules.NameWords(name).Where(x => !CountryWords.Any(set => set.Any(c => FlagRules.SameWord(x, c))) && !FlagRules.RulerWords.Contains(x)).Distinct().ToArray();

    /// <summary>
    /// Whether a flag named for this state is one of the country's, and the state to file it under ("" = the country):
    /// "Kingdom of Egypt" = (yes, ""); "United Arab Republic" under Egypt = (yes, "United Arab Republic");
    /// "East Germany" = (yes, "East Germany"); "Württemberg", "German New Guinea", "Soviet occupation zone of
    /// Germany" under Germany = (no).
    /// </summary>
    public (bool Ours, string Owner) Judge(string name)
    {
        var n = FlagRules.Norm(FlagRules.NoYears(name));
        if (n.Length < 2) return (false, "");
        if (_selfNames.Contains(n)) return (true, "");
        // a ruler's own banner ("Louis II of Hungary"), a court or a company ("Supreme Court of India"): no state
        if (FlagRules.IsPerson(name) || FlagRules.IsOrganisation(name)) return (false, "");
        if (StateOf(name) is { } st) return (true, OwnerName(st));
        if (_oldNames.Contains(n)) return (true, "");
        if (PartWords.IsMatch(name)) return (false, "");
        if (!HoldsCountry(name, out string[] extra, out var noun)) return (false, "");
        if (extra.Length == 0) return (true, "");
        // German New Guinea, Italian East Africa: the country's adjective and another place, a colony
        if (!noun) return (false, "");
        // Dutch Brazil, French Algeria: another country's colony
        if (!extra.Any(IsDirection) && ForeignRuler(name)) return (false, "");
        // East Germany, North Korea: another state named after the country, a country of its own; Western Australia,
        // Lower Austria, South West State of Somalia: a part of it
        if (extra.Any(IsDirection)) return FlagRules.Countries.Contains(FlagRules.Norm(Clean(name))) ? (true, Clean(name)) : (false, "");
        // Austria-Hungary: another state named after the country
        if (extra.Any(x => CountryNouns.Any(c => FlagRules.SameWord(x, c)))) return (true, Clean(name));
        // "Perhimpunan Indonesia", "Young Italy": a body named after the country, not a state of it
        // (a dynasty's name is fine: "Hafsid Tunisia", "Hashemite", "Kuwait Al-Sulami")
        if (!Regex.IsMatch(name, @"\b(?:Al|El)[- ]\p{Lu}")
            && extra.Any(x => !FlagRules.IsRegimeWord(x) && !LabelWords.Contains(x) && !Regex.IsMatch(x, "(?:id|yad|ite)$", RegexOptions.IgnoreCase)))
            return (false, "");
        // "Divided Germany", "Hashemite Kingdom of Jordan": the country
        return (true, "");
    }

    /// <summary>The country's plain name ("Korea", "Korean"), not a state's form of it ("Republic of Korea").</summary>
    public bool IsBare(string name)
    {
        var n = FlagRules.Norm(FlagRules.NoYears(name));
        return n.Length == 0 || n == FlagRules.Norm(Self.Label) || Self.Demonyms.Any(d => FlagRules.Norm(d) == n);
    }

    /// <summary>A name of a part of a country or an occupation zone (never a national flag).</summary>
    public static bool IsPartName(string name) => PartWords.IsMatch(name);

    /// <summary>The name to file a past state's flag under: "" when it is the country under another government.</summary>
    public string OwnerName(PastState s) => IsSameName(s.Label) ? "" : s.Label;

    private static string Clean(string name)
    {
        var s = FlagRules.NoYears(name).Trim();
        s = Regex.Replace(s, @"^(?:the)\s+", "", RegexOptions.IgnoreCase);
        return s.Length > 0 ? char.ToUpperInvariant(s[0]) + s[1..] : s;
    }

    private static readonly Regex StateType = new(
        @"\b(sovereign state|country|kingdom|empire|republic|colony|protectorate|dominion|confederation|federation|sultanate|emirate|caliphate|khanate|khedivate|monarchy|principality|duchy|realm|tsardom|client state|puppet state|unrecognized state|tributary state|provisional government|mandate|historical state|union)\b",
        RegexOptions.IgnoreCase);
    // never a state of its own: occupation, a province, a treaty, a government
    private static readonly Regex NonStateType = new(
        @"\b(occupied territory|military occupation|administrative division|province|vilayet|sanjak|district|gau|treaty|international organization|cabinet|zone|prehistory|periodization|government of)\b",
        RegexOptions.IgnoreCase);
    // not a state unless it is also called one ("administrative territorial entity|confederation": the German Confederation)
    private static readonly Regex WeakType = new(@"\b(administrative|dependent territory|ancient civilization|historical period|historical region)\b", RegexOptions.IgnoreCase);
    private static readonly Regex StrongType = new(
        @"\b(sovereign state|country|kingdom|empire|republic|confederation|federation|sultanate|emirate|caliphate|khanate|khedivate|principality|duchy|tsardom|monarchy)\b",
        RegexOptions.IgnoreCase);

    private static bool IsStateType(string types) =>
        StateType.IsMatch(types) && !NonStateType.IsMatch(types) && (!WeakType.IsMatch(types) || StrongType.IsMatch(types));

    // which predecessors are the country's own past: states, not provinces / occupation zones / periods; reached
    // through a kept state (Prussia is left out, so the Electorate of Saxony behind it is too); not living beside
    // the country's own states (Prussia inside the German Reich, the All-Palestine Government beside Egypt)
    private IEnumerable<PastState> Keep(List<PastState> all)
    {
        // the country's own states with known years ("Medieval Egypt", with no end, says nothing about who lived beside it)
        var mine = all.Where(s => s.Depth >= 1 && HoldsCountry(s.Label, out var o) && !o && StateType.IsMatch(s.Types) && s.Start != null && s.End != null).ToList();
        var blocked = new HashSet<string>();
        var kept = new List<PastState>();
        foreach (var s in all.Where(s => s.Depth >= 1).OrderBy(s => s.Depth))
        {
            if (s.Parents.Length > 0 && s.Parents.All(blocked.Contains)) { blocked.Add(s.Qid); continue; }
            var isState = s.Label.Length > 0 && !Regex.IsMatch(s.Label, @"^Q\d+$") && IsStateType(s.Types);
            if (!isState) continue; // a province or a period: passed through, not kept
            if (!mine.Contains(s) && s.Start is { } a && s.End is { } b && b >= a)
            {
                var overlap = mine.Where(m => m != s).Sum(m => Math.Max(0, Math.Min(b, m.End!.Value) - Math.Max(a, m.Start!.Value)));
                if (overlap >= 20 || overlap * 2 >= Math.Max(1, b - a)) { blocked.Add(s.Qid); _beside.Add(s); continue; }
            }
            kept.Add(s);
        }
        return kept;
    }

    /// <summary>
    /// States left out for living beside the country's own that its "Flag of X" page shows in its own history
    /// (the United Arab Republic on Syria's page, whose years Wikidata gives as overlapping Syria's): kept after all.
    /// </summary>
    public void Confirm(IEnumerable<string> headings, IEnumerable<string> files)
    {
        var names = headings.Select(h => FlagRules.Norm(FlagRules.NoYears(FlagRules.HeadPart(h)))).Where(h => h.Length > 2).ToList();
        var fileSet = files.Select(f => FlagRules.Norm(f)).ToHashSet();
        foreach (var s in _beside.ToList())
        {
            var labels = s.Aliases.Append(s.Label).Select(FlagRules.Norm).Where(l => l.Length > 3).ToList();
            var named = names.Any(h => labels.Any(l => h == l || Regex.IsMatch(h, @"(^|\s)" + Regex.Escape(l) + @"($|\s)")));
            var shown = s.Flags.Any(f => fileSet.Contains(FlagRules.Norm(f.File)));
            if (!named && !shown) continue;
            _beside.Remove(s);
            States.Add(s);
        }
    }

    // ---------------- Wikidata ----------------

    /// <summary>The country and the states before it, with English / Arabic names, years and flags, in one query.</summary>
    public static async Task<Lineage?> LoadAsync(string qid, string name, CancellationToken ct = default)
    {
        const string P = "(wdt:P1365|^wdt:P1366|wdt:P155|^wdt:P156)";
        var q = $@"SELECT ?s (MIN(?dd) AS ?d) (SAMPLE(?l) AS ?label) (SAMPLE(?a) AS ?ar) (SAMPLE(?st) AS ?start) (SAMPLE(?en) AS ?end)
 (GROUP_CONCAT(DISTINCT ?al; separator=""|"") AS ?aliases) (GROUP_CONCAT(DISTINCT ?tl; separator=""|"") AS ?types)
 (GROUP_CONCAT(DISTINCT ?dem; separator=""|"") AS ?dems) (GROUP_CONCAT(DISTINCT STRAFTER(STR(?prev), ""entity/""); separator=""|"") AS ?prevs)
 (GROUP_CONCAT(DISTINCT CONCAT(STR(?flag), ""~"", COALESCE(STR(?fs), """"), ""~"", COALESCE(STR(?fe), """")); separator=""|"") AS ?flags) WHERE {{
  {{ VALUES ?s {{ wd:{qid} }} BIND(0 AS ?dd) }} UNION {{ wd:{qid} {P} ?s BIND(1 AS ?dd) BIND(wd:{qid} AS ?prev) }}
  UNION {{ wd:{qid} {P} ?m1 . ?m1 {P} ?s BIND(2 AS ?dd) BIND(?m1 AS ?prev) }}
  UNION {{ wd:{qid} {P} ?m1 . ?m1 {P} ?m2 . ?m2 {P} ?s BIND(3 AS ?dd) BIND(?m2 AS ?prev) }}
  OPTIONAL {{ ?s rdfs:label ?l FILTER(LANG(?l)=""en"") }}
  OPTIONAL {{ ?s rdfs:label ?a FILTER(LANG(?a)=""ar"") }}
  OPTIONAL {{ ?s skos:altLabel ?al FILTER(LANG(?al)=""en"") }}
  OPTIONAL {{ ?s wdt:P571 ?st }} OPTIONAL {{ ?s wdt:P576 ?en }}
  OPTIONAL {{ ?s wdt:P31 ?t . ?t rdfs:label ?tl FILTER(LANG(?tl)=""en"") }}
  OPTIONAL {{ ?s wdt:P1549 ?dem FILTER(LANG(?dem)=""en"") }}
  OPTIONAL {{ ?s p:P41 ?fst . ?fst ps:P41 ?flag . OPTIONAL {{ ?fst pq:P580 ?fs }} OPTIONAL {{ ?fst pq:P582 ?fe }} }}
}} GROUP BY ?s";
        var bytes = await WikiFlags.DownloadAsync("https://query.wikidata.org/sparql?format=json&query=" + Uri.EscapeDataString(q), ct);
        return FromJson(bytes, qid, name);
    }

    /// <summary>The lineage from the query's answer (also used by tests with a saved answer).</summary>
    public static Lineage? FromJson(byte[] json, string qid, string name)
    {
        using var doc = JsonDocument.Parse(json);
        var rows = doc.RootElement.GetProperty("results").GetProperty("bindings").EnumerateArray().Select(Read).Where(s => s != null).Select(s => s!).ToList();
        var self = rows.FirstOrDefault(s => s.Qid == qid);
        if (self == null) return null;
        if (self.Label.Length == 0) self = self with { Label = name };
        return new Lineage(self, rows.Where(s => s.Qid != qid));
    }

    /// <summary>Every predecessor Wikidata gave, kept or not (for checking the filters).</summary>
    public List<PastState> All { get; private set; } = new();

    private static PastState? Read(JsonElement b)
    {
        string V(string k) => b.TryGetProperty(k, out var v) ? v.GetProperty("value").GetString() ?? "" : "";
        static int? Year(string v) => v.Length > 0 && int.TryParse(v.TrimStart('+').Split('-')[0], out var y) && !v.StartsWith('-') ? y : null;
        var qid = V("s").Split('/').Last();
        if (qid.Length == 0) return null;
        var flags = V("flags").Split('|', StringSplitOptions.RemoveEmptyEntries).Select(f =>
        {
            var p = f.Split('~');
            var file = Uri.UnescapeDataString(p[0].Split('/').Last()).Replace('_', ' ');
            return (file, Year(p.ElementAtOrDefault(1) ?? ""), Year(p.ElementAtOrDefault(2) ?? ""));
        }).ToList();
        int.TryParse(V("d"), out var depth);
        return new PastState(qid, V("label"), V("ar"), V("aliases").Split('|', StringSplitOptions.RemoveEmptyEntries), Year(V("start")), Year(V("end")), depth, V("types"))
        { Demonyms = V("dems").Split('|', StringSplitOptions.RemoveEmptyEntries), Flags = flags, Parents = V("prevs").Split('|', StringSplitOptions.RemoveEmptyEntries) };
    }
}
