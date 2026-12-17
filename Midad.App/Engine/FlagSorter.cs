using System.Text.RegularExpressions;

namespace Midad.Engine;

/// <summary>A Wikipedia page read for a search: what it is and the pictures on it.</summary>
public sealed record ReadPage(string Title, PageKind Kind, List<PageItem> Items, List<PageLink> Links);

/// <summary>What the sorter found: the flags, pages of province flags (read when asked for) and other flag pages named as national.</summary>
public sealed record SortedFlags(List<WikiFlag> Flags, List<string> SubPages, List<string> FlagPages);

/// <summary>
/// Decides for every picture on a country's flag pages what it is (per the user: national flags always, political
/// flags and province flags only when asked for, nothing else): the country's own flag or the flag of a state before
/// it, a party / movement flag, a province / state flag, or something to leave out (war flags, ensigns, standards,
/// other countries' flags, occupation zones, photos ...). The page's own words decide, in this order: the row's
/// State / Use / Date cells, the caption, the file name ("Flag of the Kingdom of Egypt (1922–1958)"), then the
/// headings above it ("Historical flags > Württemberg" = a German state, not Germany). Whose flag it is comes from
/// the country's history (Wikidata), so the United Arab Republic's flag is Egypt's, Württemberg's is not.
/// </summary>
public static class FlagSorter
{
    private enum Sort { National, Political, Subdivision }

    private sealed class Pick
    {
        public required PageItem Item;
        public required ReadPage Page;
        public Sort Kind;
        public string Owner = "";
        public string Label = "";
        /// <summary>Every span of years given (two for a flag used twice: 1930–1958, 1961–1963).</summary>
        public List<YearSpan> Spans = new();
        public YearSpan? Years => FlagRules.Hull(Spans);
        /// <summary>How sure the years are: 5 top box, 4 date cell, 3 caption, 2 file name, 1 heading, 0 history.</summary>
        public int Quality;
        public bool TopBox;
        /// <summary>One of several states named in one file name ("Flag of East Germany (1949–1959), Flag of West Germany (1949–1990)").</summary>
        public bool Part;
        /// <summary>When the other state named was the country's (the heading's years: "Iraq as part of the Arab Federation (1958)").</summary>
        public YearSpan? OwnerLife;
        public int[] Adopted = [];
    }

    /// <summary>The page being read: whose it is ("" = the country's own) and when that state took up its flag.</summary>
    private sealed record Ctx(ReadPage Page, string Owner, int? Start, Lineage Lin);

    private readonly record struct Who(bool Ours, string Owner, bool Foreign, bool Country, string Label)
    {
        public bool Named => !string.IsNullOrEmpty(Label);
        public static readonly Who None = new(false, "", false, false, "");
        /// <summary>Decided by the file name (not the caption or the row).</summary>
        public bool FromFile { get; init; }
        /// <summary>Said as "Flag of X" or in the row's State cell, with no "war", "state", "royal" before it.</summary>
        public bool Plain { get; init; }
    }

    // a heading part that says "ruled by someone else": Ottoman rule, French mandate period, British occupation
    private static readonly Regex RuleWords = new(@"\b(rule|ruled|occupation|occupied|under|period|era|dynasty|domination|annexation|foreign|conquest|invasion)\b", RegexOptions.IgnoreCase);
    private static readonly Regex Generic = new(@"^(other|others|flags?|history|historical( flags)?|gallery|images?|current|today|present|modern|early|late|medieval|ancient|antiquity|middle ages|\d+(st|nd|rd|th) century)$", RegexOptions.IgnoreCase);

    public static SortedFlags Run(string country, Lineage lin, IReadOnlyList<ReadPage> pages)
    {
        var picks = new List<Pick>();
        var sub = new List<string>();
        var flagPages = new List<string>();
        // states Wikidata puts beside the country that its own flag page shows in its history (Syria: the United Arab Republic)
        foreach (var page in pages.Where(p => p.Kind == PageKind.Flag))
        {
            var shown = page.Items.Where(i => Section(i.Path, page.Kind).Kind is not (SectionKind.Skip or SectionKind.Political or SectionKind.Subdivision)).ToList();
            lin.Confirm(shown.SelectMany(i => i.Path).Distinct(), shown.Select(i => i.File));
        }
        foreach (var page in pages)
        {
            var owner = PageOwner(page, lin);
            var c = new Ctx(page, owner, PageStart(page, owner), lin);
            // infoboxes: today's flag (the first picture of the first one), former flags further down
            var boxes = page.Items.Where(i => i.From == ItemFrom.Infobox).GroupBy(i => i.Box).OrderBy(g => g.Key).ToList();
            var first = true;
            foreach (var box in boxes)
            {
                var items = box.OrderBy(i => i.BoxIndex).ToList();
                var top = first && items[0].Path.Length == 0;
                first = false;
                picks.AddRange(Infobox(items, c, top));
            }
            foreach (var it in page.Items.Where(i => i.From != ItemFrom.Infobox))
                picks.AddRange(Judge(it, c));
            foreach (var l in page.Links)
            {
                var (k, _) = Section(l.Path, page.Kind);
                if (!l.Kind.StartsWith("Main", StringComparison.OrdinalIgnoreCase) && !l.Kind.StartsWith("Further", StringComparison.OrdinalIgnoreCase)) continue;
                if (k == SectionKind.Subdivision && IsFirstLevel(l.Title) && l.Title.Contains("flag", StringComparison.OrdinalIgnoreCase) && !sub.Contains(l.Title)) sub.Add(l.Title);
                if (k == SectionKind.National && Regex.IsMatch(l.Title, @"^Flags? of ", RegexOptions.IgnoreCase) && !flagPages.Contains(l.Title)) flagPages.Add(l.Title);
            }
        }
        var flags = Merge(country, picks, lin);
        // Wikidata's flags only for the country and the states its pages show (not every state Wikidata links to it:
        // Indian princely states, Monaco under France)
        var shownOwners = picks.Where(p => p.Kind == Sort.National).Select(p => p.Owner).ToHashSet(StringComparer.OrdinalIgnoreCase);
        flags = AddWikidata(country, lin, flags, shownOwners);
        flags = StartOfToday(flags);
        flags = WikiFlags.FixCurrent(flags);
        // a flag that no longer flies has no open last period ("1930 to 1958, 1961 to now" ended by a later flag)
        flags = flags.Select(f => f.Periods.Count > 1 && !f.Current && f.Periods[^1].To == null
            ? f with { Periods = f.Periods.Take(f.Periods.Count - 1).Append((f.Periods[^1].From, (int?)Math.Max(f.Periods[^1].From, f.To ?? f.Periods[^1].From))).ToList() }
            : f).ToList();
        flags = DropVersions(flags);
        // a state that ended (Rhodesia, the Ottoman Empire) has no flag "to now"
        if (lin.Self.End is { } end && end < DateTime.Now.Year)
            flags = flags.Select(f => f.Current && f.Kind == FlagKind.National && f.Owner.Length == 0 ? f with { Current = false, To = Math.Max(end, f.From ?? end) } : f).ToList();
        return new SortedFlags(flags, sub.Take(3).ToList(), flagPages);
    }

    // "Flags of German states" yes; "List of district flags of Germany", municipal / city lists no (hundreds of flags)
    private static bool IsFirstLevel(string title) =>
        !Regex.IsMatch(title, @"\b(district|municipal\w*|cit(y|ies)|towns?|count(y|ies)|communes?|villages?|local|parish\w*|coats? of arms|emblems?)\b", RegexOptions.IgnoreCase);

    /// <summary>Whose page it is: "" for the country itself, "North Korea" for "Flag of North Korea" read under Korea.</summary>
    private static string PageOwner(ReadPage page, Lineage lin)
    {
        if (page.Kind != PageKind.Flag) return "";
        var m = Regex.Match(page.Title, @"^(?:National\s+)?Flags?\s+of\s+(?:the\s+)?(?<x>.+)$", RegexOptions.IgnoreCase);
        if (!m.Success) return "";
        var (ours, owner) = lin.Judge(m.Groups["x"].Value);
        return ours ? owner : m.Groups["x"].Value.Trim();
    }

    // when the page's state took up its flag: the "Adopted" year said to be for it ("12 July 1948 (for South Korea, by ...)",
    // after "27 January 1883 (used by the Joseon dynasty)"), else the first adopted year
    private static int? PageStart(ReadPage page, string owner)
    {
        var top = page.Items.Where(i => i.From == ItemFrom.Infobox).OrderBy(i => i.Box).ThenBy(i => i.BoxIndex).FirstOrDefault();
        if (top == null || top.Path.Length > 0) return null;
        var ms = Regex.Matches(top.Date, @"(?<![0-9])(1[5-9][0-9]{2}|20[0-9]{2})(?![0-9])");
        if (ms.Count == 0) return null;
        if (owner.Length > 0)
            for (var i = 0; i < ms.Count; i++)
            {
                var end = i + 1 < ms.Count ? ms[i + 1].Index : top.Date.Length;
                var after = top.Date[(ms[i].Index + ms[i].Length)..end];
                if (FlagRules.Norm(after).Contains(FlagRules.Norm(owner))) return int.Parse(ms[i].Value);
            }
        return ms.Select(m => int.Parse(m.Value)).Min();
    }

    // ---------------- sections ----------------

    /// <summary>
    /// What the headings above a picture say: a skipped part anywhere (military, standards ...) wins, then political,
    /// then the nearest heading that says something; the headings that say nothing are eras or places, nearest first.
    /// </summary>
    private static (SectionKind Kind, string[] Eras) Section(string[] path, PageKind page)
    {
        // "State flags" on a list page are the flags of the country's states (Austria's Länder); on a flag page, its own
        var kinds = path.Select(h => page == PageKind.List && Regex.IsMatch(FlagRules.NoYears(FlagRules.HeadPart(h)).Trim(), @"^state flags$", RegexOptions.IgnoreCase)
            ? SectionKind.Subdivision : FlagRules.HeadingKind(h)).ToArray();
        var eras = path.Where((_, i) => kinds[i] == SectionKind.Unknown).Reverse().ToArray();
        if (kinds.Contains(SectionKind.Skip)) return (SectionKind.Skip, eras);
        if (kinds.Contains(SectionKind.Political)) return (SectionKind.Political, eras);
        // "Regions > Historical flags", "Republic of China > Provinces > History": provinces' flags, of any time
        if (kinds.Contains(SectionKind.Subdivision)) return (SectionKind.Subdivision, eras);
        for (var i = kinds.Length - 1; i >= 0; i--)
            if (kinds[i] != SectionKind.Unknown)
                return (kinds[i], eras);
        return (SectionKind.Unknown, eras);
    }

    private readonly record struct EraVerdict(bool Ours, string Owner, bool Rule, bool Foreign, bool Region, string Label, YearSpan? Years);

    /// <summary>The nearest heading that names something: the country or a state before it, someone else's rule, another state, or a place (a region).</summary>
    private static EraVerdict JudgeEras(string[] eras, Lineage lin)
    {
        foreach (var era in eras)
        {
            var years = FlagRules.Hull(FlagRules.Spans(era));
            var head = FlagRules.NoYears(FlagRules.HeadPart(era));
            if (head.Length == 0 || Generic.IsMatch(head)) continue;
            var parts = Regex.Split(head, @",\s*(?:and\s+)?|\s+and\s+|\s+&\s+|\s*/\s*|\s+(?:as (?:a )?part of|as|within|inside)\s+").Select(p => p.Trim()).Where(p => p.Length > 1).ToList();
            foreach (var part in parts)
            {
                var (ours, owner) = lin.Judge(part);
                if (ours) return new EraVerdict(true, ShortOwner(owner, part), false, false, false, part, years);
            }
            // "French Algeria (1830–1962)", "Dutch Brazil": another country's rule
            if (RuleWords.IsMatch(head) || parts.Any(lin.IsColonyName)) return new EraVerdict(false, "", true, false, false, head, years);
            if (parts.Any(p => FlagRules.LooksLikeState(p))) return new EraVerdict(false, "", false, true, false, head, years);
            return new EraVerdict(false, "", false, false, true, head, years);
        }
        return new EraVerdict(false, "", false, false, false, "", null);
    }

    // a heading's owner is a state's name, not a sentence
    private static string ShortOwner(string owner, string part) => owner.Length > 45 || Regex.IsMatch(owner, @"\b(under|by|during|after|before|with)\b", RegexOptions.IgnoreCase) ? "" : owner;

    // ---------------- one picture ----------------

    /// <summary>The words that say what the flag is used for: the Use cell, else the start of the caption.</summary>
    private static string UseText(PageItem it)
    {
        if (it.Use.Length > 0) return it.Use;
        var c = it.Caption;
        if (it.From == ItemFrom.Table && it.Date.Length > 0) c = c.Replace(it.Date, " ");
        if (it.Description.Length > 0 && it.From == ItemFrom.Table) c = c.Replace(it.Description, " ");
        c = Regex.Replace(c, @"^\s*\d{1,2}\s*[:×x]\s*\d{1,2}\s+", "");
        var cut = Regex.Match(c, @"^.{0,200}?(?:\.(?=\s+[A-Z])|;|$)", RegexOptions.Singleline);
        return Regex.Replace(cut.Success ? cut.Value : c, @"\s+", " ").Trim();
    }

    private static IEnumerable<Pick> Judge(PageItem it, Ctx c)
    {
        var who = Whose(it, UseText(it), c.Lin);
        // one picture, two states' flags: "Flag of the United Arab Republic (1958–1971), Flag of Syria (1980–2024)"
        if (who.Ours && who.FromFile)
        {
            var parts = FlagRules.FileSubjects(it.File).Select(f => (f, j: c.Lin.Judge(FlagRules.NoYears(f.Subject).Trim()))).Where(x => x.j.Ours).ToList();
            if (parts.Count > 1)
            {
                foreach (var (f, j) in parts)
                    if (JudgeOne(it, c, new Who(true, j.Owner, false, false, f.Subject) { FromFile = true }, FlagRules.Spans(f.Brackets)) is { } p)
                    {
                        p.Part = true;
                        yield return p;
                    }
                yield break;
            }
        }
        if (JudgeOne(it, c, who, null) is { } one) yield return one;
    }

    private static Pick? JudgeOne(PageItem it, Ctx c, Who who, List<YearSpan>? partSpans)
    {
        var page = c.Page;
        if (FlagRules.NotAFlagFile(it.File)) return null;
        if (it.From == ItemFrom.Table && it.Width is > 0 and < 40) return null; // colour tables, small icons
        if (page.Kind == PageKind.Article) return null;
        var (kind, eras) = Section(it.Path, page.Kind);
        if (kind == SectionKind.Skip) return null;
        var use = UseText(it);
        if (kind == SectionKind.Political)
        {
            if (FlagRules.IsForm(it.File)) return null;
            var (ps, pq) = SpansOf(it, eras);
            return new Pick { Item = it, Page = page, Kind = Sort.Political, Label = PartyName(it, use), Spans = ps, Quality = pq };
        }
        if (Excluded(it, use, who)) return null;
        // another country's flag ("Flag of Italy (1861–1946) crowned" for Italian Somaliland, the Union Jack for
        // Australia): that country's, whatever the caption says
        if (ForeignOnly(it.File, c.Lin)) return null;
        // a design part shows former flags only in its colour tables, by file name ("Flag of Syria (1963–1972).svg");
        // its other pictures are versions of today's flag (metallic gold, construction)
        if (kind == SectionKind.Design && (it.From is ItemFrom.Thumb or ItemFrom.Inline || !who.Ours || FlagRules.Spans(FlagRules.FileName(it.File)).Count == 0)) return null;
        // the provinces part: a province's flag, or a state that is now part of the country (a princely state under India)
        if (kind == SectionKind.Subdivision)
            return who.Country || who.Ours && who.Owner.Length == 0 && c.Lin.IsBare(who.Label) ? null
                : Province(it, page, who.Named ? who.Label : JudgeEras(eras, c.Lin).Label, eras);
        var era = JudgeEras(eras, c.Lin);
        // "Historical flags > Occitania > Free Cities of Menton and Roquebrune": a place's own past, with the provinces
        if (page.Kind == PageKind.List && era.Region && !(who.Ours && who.Owner.Length == 0))
            return who.Country ? null : Province(it, page, who.Named ? who.Label : era.Label, eras);
        if (who.Ours) return National(it, c, who.Owner, who.Label, eras, partSpans);
        if (who.Named && (who.Foreign || who.Country))
        {
            // a flag the country used under another state's name, in its own page's history (the United Arab Republic's on Egypt's page)
            if (page.Kind == PageKind.Flag && era.Ours && !who.Country && HasYears(it) && National(it, c, Clean(who.Label), who.Label, eras) is { } other)
            {
                other.OwnerLife = era.Years;
                return other;
            }
            // "Historical flags > Württemberg": a state of the country, shown with the province flags
            if (page.Kind == PageKind.List && era.Region && !who.Country)
                return Province(it, page, who.Label, eras);
            return null;
        }
        // a named body that is no state of the country ("Indische Partij", "PETA", "Brigate Garibaldi", "Hotel Yamato
        // flag"): not a national flag, whatever heading it is under
        if (who.Named && !IsGenericName(who.Label)) return null;
        // a picture in the text that names no flag is a photo ("Fangschnur Fahnenbegleitung.png", soldiers with a flag)
        if (!who.Named && (it.From is ItemFrom.Thumb or ItemFrom.Inline) && !it.File.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) return null;
        // nothing named: the headings say
        if (era.Ours) return National(it, c, era.Owner.Length > 0 ? era.Owner : c.Owner, era.Label, eras);
        if (era.Rule || era.Foreign) return null;
        if (era.Region) return page.Kind == PageKind.List ? Province(it, page, era.Label, eras) : null;
        if (kind == SectionKind.National || page.Kind == PageKind.Flag && it.Path.Length == 0)
            return National(it, c, c.Owner, "", eras);
        return null;
    }

    /// <summary>War flags, ensigns, standards, hanging / unofficial forms, flags never used.</summary>
    private static bool Excluded(PageItem it, string use, Who who)
    {
        if (Regex.IsMatch(it.Date, @"\b(not used|never used|unused|never adopted|propos\w*)\b", RegexOptions.IgnoreCase)) return true;
        if (FlagRules.IsNotNational(use)) return true;
        var name = FlagRules.FileName(it.File);
        // the file's own words: "War Ensign of Germany", "Standard of the President of ..." (unless the caption calls it
        // the national flag: "British Raj Red Ensign.svg", "National Flag of India ... (1880–1947)")
        if (FlagRules.IsNotNational(Regex.Replace(name, @"\(.*?\)", " ")) && !FlagRules.IsNationalUse(use)) return true;
        // a ruler's own banner: "Flag of Louis II of Hungary", "Mohammad Shah Qajar Flag", "Flag Peter II of Portugal"
        if (FlagRules.FileSubjects(it.File).Any(f => FlagRules.IsPerson(f.Subject)) || FlagRules.TextSubject(use) is { } ts && FlagRules.IsPerson(ts.Subject)) return true;
        // a form ("(war)", "(state)", "vertical") unless its row calls it the flag of the country or a state before it
        // ("Flag of the German Confederation (war).svg": "Flag of the German Confederation, used in 1848–1849 ...")
        if (!FlagRules.IsForm(it.File) || FlagRules.IsNationalUse(use)) return false;
        var otherForm = FlagRules.IsForm(Regex.Replace(name, @"\((?:state|civil|war|naval)\)", "", RegexOptions.IgnoreCase));
        return otherForm || !(who.Ours && who.Plain);
    }

    private static bool HasYears(PageItem it) => SpansOf(it, []).Spans.Count > 0;

    /// <summary>Whose flag the picture's own words say it is: the row's State cell, the Use cell or caption, "used in ..." in the file name, the file name.</summary>
    private static Who Whose(PageItem it, string use, Lineage lin)
    {
        var names = new List<(string Name, bool Plain, bool File)>();
        if (it.Subject.Length > 0) names.Add((it.Subject, true, false));
        if (FlagRules.TextSubject(use) is { } t)
            names.Add((t.Subject, t.Type.Length == 0 || Regex.IsMatch(t.Type, @"^(the|national|civil)$", RegexOptions.IgnoreCase), false));
        var files = FlagRules.FileSubjects(it.File);
        foreach (var (_, brackets, _) in files)
        {
            var u = Regex.Match(brackets, @"\bused (?:in|by) (?:the )?(?<x>[^,;]+)", RegexOptions.IgnoreCase);
            if (u.Success) names.Add((u.Groups["x"].Value, false, false));
        }
        names.AddRange(files.Select(f => (f.Subject, false, true)));
        var years = FlagRules.Hull(SpansOf(it, []).Spans);
        Who? first = null, foreign = null, unknown = null;
        foreach (var (raw, plain, file) in names)
        {
            var name = FlagRules.NoYears(raw).Trim();
            if (name.Length < 2) continue;
            var (ours, owner) = lin.Judge(name);
            if (ours && owner.Length == 0 && !file && files.Count == 1 && !lin.IsBare(name)
                && lin.Judge(FlagRules.NoYears(files[0].Subject).Trim()) is { Ours: true, Owner.Length: > 0 } named && Fits(lin, named.Owner, years))
                return new Who(true, named.Owner, false, false, name) { Plain = plain };
            if (ours)
            {
                // a state whose years do not hold the flag's is the wrong one ("Provisional Central Government of
                // Vietnam", 1948–1949, for a flag of 1948–1975): another name may fit
                var w = new Who(true, owner, false, false, name) { FromFile = file, Plain = plain };
                if (Fits(lin, owner, years)) return w;
                first ??= lin.IsSameName(name) ? w with { Owner = "" } : w;
                continue;
            }
            var country = FlagRules.Countries.Contains(FlagRules.Norm(name));
            if (country || FlagRules.LooksLikeState(name)) foreign ??= new Who(false, "", true, country, name);
            else unknown ??= new Who(false, "", false, false, name);
        }
        return first ?? foreign ?? unknown ?? Who.None;
    }

    // the state lived in most of the flag's years (or the flag's years lie within its life)
    private static bool Fits(Lineage lin, string owner, YearSpan? years)
    {
        if (owner.Length == 0 || years is not { From: { } a } y || lin.StateOf(owner) is not { Start: { } s0 } st) return true;
        var now = DateTime.Now.Year;
        int b = y.To ?? (y.Current ? now : a), e0 = st.End ?? now;
        if (a >= s0 - 2 && b <= e0 + 2) return true;
        var common = Math.Min(b, e0) - Math.Max(a, s0) + 1;
        return common > 0 && common * 2 >= b - a + 1;
    }

    // words that name no one: "the flag for use", "national colours", "the tricolour"
    private static readonly HashSet<string> GenericWords = new(StringComparer.OrdinalIgnoreCase)
        { "use", "used", "independence", "design", "version", "tricolour", "tricolor", "bicolour", "bicolor", "colours", "colors", "banner",
          "years", "time", "nation", "people", "country", "homeland", "motherland", "fatherland", "liberty", "freedom", "peace", "war", "this", "that" };

    private static bool IsGenericName(string label) => FlagRules.NameWords(label).All(GenericWords.Contains);

    // a file named only after other countries of today ("Flag of Italy (1861-1946) crowned.svg" for Somalia, "Flag of the
    // United Kingdom (1-2).svg" for Australia), and not "also used in" this one
    private static bool ForeignOnly(string file, Lineage lin)
    {
        var subjects = FlagRules.FileSubjects(file);
        if (subjects.Count == 0) return false;
        foreach (var (s, brackets, _) in subjects)
        {
            var u = Regex.Match(brackets, @"\bused (?:in|by) (?:the )?(?<x>[^,;]+)", RegexOptions.IgnoreCase);
            if (u.Success && lin.Judge(u.Groups["x"].Value).Ours) return false;
            var n = FlagRules.NoYears(s).Trim();
            if (!FlagRules.IsCurrentCountry(n) || lin.Judge(n).Ours) return false;
        }
        return true;
    }

    private static string Clean(string name)
    {
        var s = Regex.Replace(FlagRules.NoYears(name).Trim(), @"^(?:the)\s+", "", RegexOptions.IgnoreCase);
        return s.Length > 0 ? char.ToUpperInvariant(s[0]) + s[1..] : s;
    }

    private static Pick? National(PageItem it, Ctx c, string owner, string label, string[] eras, List<YearSpan>? partSpans = null)
    {
        var (spans, q) = SpansOf(it, eras);
        // the years written after this state's name in the file name, not the whole file name's
        if (partSpans is { Count: > 0 } && q <= 2) (spans, q) = (partSpans, 2);
        if (spans.Count == 0 && owner.Length > 0 && c.Lin.StateOf(owner) is { Start: not null } st)
            (spans, q) = ([new YearSpan(st.Start, st.End, st.End == null)], 0);
        // a picture with no years at all is decoration or a comparison, not a flag in the country's history
        if (spans.Count == 0) return null;
        var y = FlagRules.Hull(spans)!.Value;
        // on another state's flag page (Flag of North Korea, read for Korea) the country's name in a state's form
        // ("Democratic People's Republic of Korea") is that state; flags from before it took up its own stay the country's
        if (owner.Length == 0 && c.Owner.Length > 0 && !c.Lin.IsBare(label) && (y.Current || (y.To ?? int.MaxValue) > (c.Start ?? int.MinValue) || y.From >= c.Start))
            owner = c.Owner;
        return new Pick { Item = it, Page = c.Page, Kind = Sort.National, Owner = owner, Label = label, Spans = spans, Quality = q };
    }

    private static Pick Province(PageItem it, ReadPage page, string label, string[] eras)
    {
        var (spans, q) = SpansOf(it, eras);
        if (label.Length == 0) label = FlagRules.TextSubject(UseText(it))?.Subject ?? FlagRules.FileSubjects(it.File).Select(f => f.Subject).FirstOrDefault() ?? "";
        return new Pick { Item = it, Page = page, Kind = Sort.Subdivision, Label = Clean(label), Spans = spans, Quality = q };
    }

    private static string PartyName(PageItem it, string use)
    {
        if (it.Subject.Length > 0) return it.Subject;
        if (FlagRules.TextSubject(use) is { } t) return Clean(t.Subject);
        var s = FlagRules.NoYears(use).Trim();
        if (s.Length is > 0 and < 80) return s;
        return FlagRules.FileSubjects(it.File).Select(f => f.Subject).FirstOrDefault() ?? FlagRules.FileName(it.File);
    }

    /// <summary>The years, from the surest place that has them: Date cell, caption, file name, heading.</summary>
    private static (List<YearSpan> Spans, int Quality) SpansOf(PageItem it, string[] eras)
    {
        var date = FlagRules.Spans(it.Date, loneYear: true);
        if (date.Count > 0) return (date, 4);
        var cap = FlagRules.Spans(it.From == ItemFrom.Table ? it.Use : it.Caption);
        if (cap.Count > 0) return (cap, 3);
        var file = FlagRules.Spans(FlagRules.FileName(it.File));
        if (file.Count > 0) return (file, 2);
        foreach (var e in eras)
        {
            var s = FlagRules.Spans(e);
            if (s.Count > 0) return (s, 1);
        }
        return ([], 0);
    }

    // ---------------- infoboxes ----------------

    private static IEnumerable<Pick> Infobox(List<PageItem> box, Ctx c, bool top)
    {
        var (kind, eras) = Section(box[0].Path, c.Page.Kind);
        if (kind is SectionKind.Skip or SectionKind.Political or SectionKind.Subdivision) yield break;
        if (top)
        {
            // the page's flag: today's (its "Adopted" years decide when it began); the rest of the box are its forms
            var main = box[0];
            if (FlagRules.NotAFlagFile(main.File)) yield break;
            var spans = FlagRules.Spans(main.Date);
            var now = spans.FirstOrDefault(s => s.Current);
            var adopted = Regex.Matches(main.Date, @"(?<![0-9])(1[5-9][0-9]{2}|20[0-9]{2})(?![0-9])").Select(m => int.Parse(m.Value)).Distinct().Order().ToArray();
            var years = now.Current ? now : adopted.Length == 1 ? new YearSpan(adopted[0], null, true) : new YearSpan(null, null, true);
            yield return new Pick { Item = main, Page = c.Page, Kind = Sort.National, Owner = c.Owner, Spans = [years], Quality = 5, TopBox = true, Adopted = adopted };
            // a former version marked "historical" (France 1974–2020)
            foreach (var it in box.Skip(1))
                if (it.Fiav.Contains("historical", StringComparison.OrdinalIgnoreCase) && FlagRules.IsNationalUse(it.Use) && !FlagRules.NotAFlagFile(it.File)
                    && SpansOf(it, []) is { Spans.Count: > 0 } h)
                    yield return new Pick { Item = it, Page = c.Page, Kind = Sort.National, Owner = c.Owner, Spans = h.Spans, Quality = h.Quality };
            yield break;
        }
        // a former flag's box: its civil (national) flag, else its first picture
        var pick = box.FirstOrDefault(i => Civil(i.Fiav)) ?? box.FirstOrDefault(i => FlagRules.IsNationalUse(i.Use)) ?? box[0];
        if (FlagRules.NotAFlagFile(pick.File) || Regex.IsMatch(pick.Use, @"\b(standard|war|naval|jack|president)", RegexOptions.IgnoreCase) && !FlagRules.IsNationalUse(pick.Use)) yield break;
        var who = Whose(pick, pick.Use, c.Lin);
        var era = JudgeEras(eras, c.Lin);
        var owner = who.Ours ? who.Owner : era.Ours ? era.Owner : c.Owner;
        if (who.Named && !who.Ours && who.Country) yield break;
        var (y, q) = SpansOf(pick, eras);
        // "Adopted 1867 (first 2:3 ratio) 1933 (second 3:5 ratio)": the file name's years say more than the first adopted year
        if (q == 4 && FlagRules.Spans(pick.Date).All(s => s.From == s.To) && FlagRules.Spans(FlagRules.FileName(pick.File)) is { Count: > 0 } fy)
            (y, q) = (fy, 2);
        if (y.Count == 0) yield break;
        yield return new Pick { Item = pick, Page = c.Page, Kind = Sort.National, Owner = owner, Label = who.Label, Spans = y, Quality = q };
    }

    // FIAV "110100": the first digit is civil use on land, the national flag
    private static bool Civil(string fiav) => Regex.Match(fiav, @"\b[01]{6}\b") is { Success: true } m && m.Value[0] == '1';

    // ---------------- together ----------------

    private sealed class Group
    {
        public required List<Pick> Picks;
        public required string Owner;
        public required List<YearSpan> Spans;
        public int Quality;
        public bool TopBox;
        public bool Part;
        public string Label = "";
        public string File => Picks[0].Item.File;
        public YearSpan? Years => FlagRules.Hull(Spans);
    }

    private static List<WikiFlag> Merge(string country, List<Pick> picks, Lineage lin)
    {
        var versions = picks.Where(p => p.Kind == Sort.National && p.Item.From == ItemFrom.Table)
            .GroupBy(p => (p.Page.Title, string.Join(">", p.Item.Path), p.Item.Caption, p.Item.Date, p.Item.Use))
            .Where(g => g.Select(p => p.Item.File).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            .SelectMany(g => g.OrderBy(p => p.Item.Order).Skip(1)).ToHashSet();
        picks = picks.Where(p => !versions.Contains(p)).ToList();
        var groups = new List<Group>();
        foreach (var g in picks.Where(p => p.Kind == Sort.National).GroupBy(p => (p.Item.File.ToLowerInvariant(), p.Owner.ToLowerInvariant())))
        {
            var list = g.ToList();
            var top = list.FirstOrDefault(p => p.TopBox);
            var bestQ = list.Max(p => p.Quality);
            var best = top != null ? [top] : list.Where(p => p.Quality == bestQ).ToList();
            var spans = best.SelectMany(p => p.Spans).ToList();
            if (top is { Years.From: null } && list.Where(p => !p.TopBox).SelectMany(p => p.Spans).Where(s => s.Current && s.From != null).Select(s => s.From).Max() is { } began)
                spans = [new YearSpan(began, null, true)];
            var owner = list[0].Owner;
            // today's flag is the country's own, whatever other rows using the same picture call it (Italy's tricolour,
            // also the Italian Social Republic's)
            var label = top != null ? "" : list.Select(p => p.Label).FirstOrDefault(l => l.Length > 0) ?? "";
            // a picture used again by another state (Iraq's 1921 flag, the Arab Federation's in 1958): its years
            // outside that state's life are the country's own
            (int From, int To)? life = lin.StateOf(owner) is { Start: { } s0, End: { } e0 } ? (s0, e0)
                : list.Select(p => p.OwnerLife).FirstOrDefault(l => l?.From != null) is { } ol ? (ol.From!.Value, ol.To ?? (ol.Current ? DateTime.Now.Year : ol.From!.Value)) : null;
            if (top == null && owner.Length > 0 && life is var (ls, le))
            {
                var blocks = Blocks(spans);
                var outside = blocks.Where(b => (b.To ?? int.MaxValue) < ls - 1 || b.From > le + 1).ToList();
                if (outside.Count > 0 && outside.Count < blocks.Count)
                {
                    groups.Add(new Group { Picks = list, Owner = "", Spans = outside.Select(ToSpan).ToList(), Quality = bestQ });
                    spans = blocks.Except(outside).Select(ToSpan).ToList();
                }
            }
            groups.Add(new Group { Picks = list, Owner = owner, Spans = spans, Quality = top?.Quality ?? bestQ, TopBox = top != null, Part = list.All(p => p.Part), Label = label });
        }
        // one picture, two names for the same years (West Germany's flag is today's Germany's; Southern Rhodesia's
        // 1964 flag, Rhodesia's from 1965; "Republic of Korea" on Korea's list, "South Korea" on its own page):
        // the surer name stays. Two states named in one file name both stay (East and West Germany in 1949).
        int Rank(Group g)
        {
            if (g.Owner.Length == 0) return g.TopBox || lin.IsBare(g.Label) ? 4 : 1;
            var st = lin.StateOf(g.Owner);
            var from = g.Years?.From;
            return st?.Start == null || from == null || st.Start <= from + 1 && from <= (st.End ?? int.MaxValue) ? 3 : 2;
        }
        var drop = new HashSet<Group>();
        for (var i = 0; i < groups.Count; i++)
            for (var j = i + 1; j < groups.Count; j++)
            {
                var (a, b) = (groups[i], groups[j]);
                if (drop.Contains(a) || drop.Contains(b) || !Same(a.File, b.File) || a.Part && b.Part || !Overlap(a.Years, b.Years)) continue;
                var ka = (Rank(a), a.Quality, a.Picks.Count);
                var kb = (Rank(b), b.Quality, b.Picks.Count);
                drop.Add(ka.CompareTo(kb) >= 0 ? b : a);
            }
        var flags = new List<WikiFlag>();
        var national = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in groups.Where(g => !drop.Contains(g)))
        {
            var b = g.Picks.FirstOrDefault(p => p.TopBox) ?? g.Picks.OrderByDescending(p => p.Quality).ThenBy(p => p.Page.Kind).First();
            flags.Add(Make(country, b, g.Picks, FlagKind.National, g.Spans, g.Owner, g.Label) with { FromTopBox = g.TopBox, AdoptedYears = b.TopBox ? b.Adopted : [] });
            national.Add(b.Item.File);
        }
        var political = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in picks.Where(p => p.Kind == Sort.Political && !national.Contains(p.Item.File)).GroupBy(p => p.Item.File, StringComparer.OrdinalIgnoreCase))
        {
            var b = g.OrderByDescending(p => p.Quality).First();
            flags.Add(Make(country, b, g.ToList(), FlagKind.Political, b.Spans, "", g.Select(p => p.Label).FirstOrDefault(l => l.Length > 0) ?? ""));
            political.Add(b.Item.File);
        }
        foreach (var g in picks.Where(p => p.Kind == Sort.Subdivision && !national.Contains(p.Item.File) && !political.Contains(p.Item.File)).GroupBy(p => p.Item.File, StringComparer.OrdinalIgnoreCase))
        {
            var b = g.OrderByDescending(p => p.Quality).First();
            flags.Add(Make(country, b, g.ToList(), FlagKind.Subdivision, b.Spans, "", g.Select(p => p.Label).FirstOrDefault(l => l.Length > 0) ?? ""));
        }
        return flags;
    }

    private static YearSpan ToSpan((int From, int? To) b) => new(b.From, b.To, b.To == null);

    // the periods a flag was used in, overlapping or touching ones joined
    private static List<(int From, int? To)> Blocks(IEnumerable<YearSpan> spans)
    {
        var list = new List<(int From, int? To)>();
        foreach (var s in spans.Where(s => s.From != null).OrderBy(s => s.From))
        {
            int? to = s.Current ? null : s.To ?? s.From;
            if (list.Count > 0 && (list[^1].To == null || s.From <= list[^1].To + 1))
            {
                var last = list[^1];
                list[^1] = (last.From, last.To == null || to == null ? null : Math.Max(last.To.Value, to.Value));
            }
            else list.Add((s.From!.Value, to));
        }
        return list;
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    // years in common, more than the year one ended and the other began (West Germany 1949–1990, Germany 1990–1996); unknown years: the same
    private static bool Overlap(YearSpan? a, YearSpan? b)
    {
        if (a is not { } x || b is not { } y) return true;
        static int S(YearSpan s) => s.From ?? int.MinValue;
        static int E(YearSpan s) => s.To ?? (s.Current ? DateTime.Now.Year : s.From ?? int.MaxValue);
        if (S(x) == E(x) || S(y) == E(y)) return S(x) <= E(y) && S(y) <= E(x);
        return S(x) < E(y) && S(y) < E(x);
    }

    private static WikiFlag Make(string country, Pick b, List<Pick> all, FlagKind kind, List<YearSpan> spans, string owner, string label)
    {
        var years = FlagRules.Hull(spans);
        var blocks = Blocks(spans);
        // Wikipedia's own small picture (a standard size, ready made); the widest one shown
        var thumb = all.OrderByDescending(p => p.Item.Width is >= 120 and <= 330 ? 1 : 0).ThenByDescending(p => p.Item.Width).Select(p => p.Item.ThumbUrl).FirstOrDefault(t => t.Length > 0);
        var caption = b.Item.From == ItemFrom.Table ? $"{b.Item.Date} {b.Item.Use} {b.Item.Subject}".Trim() : b.Item.Caption;
        if (caption.Length == 0) caption = b.Item.Use;
        return new WikiFlag(country, b.Item.File, years?.From, years?.To, years?.Current ?? false, label, caption, kind)
        {
            Owner = kind == FlagKind.National ? owner : "",
            Section = string.Join(" > ", b.Item.Path),
            ThumbUrl = thumb,
            Found = "Wikipedia",
            Periods = blocks.Count > 1 ? blocks : [],
        };
    }

    /// <summary>
    /// Flags Wikidata knows for the country and the states before it that the pages do not show (Iraq 1991–2004),
    /// and years for flags the pages give none. Another country's flag listed for a state is left out (the Union
    /// Jack for Southern Rhodesia in 1979).
    /// </summary>
    private static List<WikiFlag> AddWikidata(string country, Lineage lin, List<WikiFlag> flags, HashSet<string> shownOwners)
    {
        var known = flags.Where(f => f.Kind == FlagKind.National).GroupBy(f => f.FileTitle.ToLowerInvariant() + "|" + f.Owner.ToLowerInvariant())
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var files = flags.Select(f => f.FileTitle).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var list = new List<WikiFlag>(flags);
        foreach (var s in new[] { lin.Self }.Concat(lin.States))
        {
            var owner = s == lin.Self ? "" : lin.OwnerName(s);
            if (owner.Length > 0 && !shownOwners.Contains(owner)) continue;
            foreach (var (file, from, to) in s.Flags)
            {
                if (FlagRules.NotAFlagFile(file) || FlagRules.IsForm(file) || FlagRules.IsNotNational(Regex.Replace(FlagRules.FileName(file), @"\(.*?\)", " "))) continue;
                if (ForeignFile(file, lin)) continue;
                var subjects = FlagRules.FileSubjects(file);
                // named after something else ("Flag of Herat until 1842", "Nadir Shah Flag"): not the country's flag
                if (subjects.Count > 0 && !subjects.Any(f => lin.Judge(FlagRules.NoYears(f.Subject).Trim()).Ours)) continue;
                var mine = subjects.Count > 1 ? subjects.FirstOrDefault(f => lin.Judge(FlagRules.NoYears(f.Subject).Trim()) is { Ours: true } j && j.Owner.Equals(owner, StringComparison.OrdinalIgnoreCase)) : default;
                var fy = FlagRules.Hull(FlagRules.Spans(mine.Subject != null ? mine.Brackets : FlagRules.FileName(file)));
                int? f0 = from ?? fy?.From, t0 = to ?? fy?.To;
                if (f0 == null && s.Flags.Count == 1) { f0 = s.Start; t0 ??= s.End; }
                var current = s == lin.Self && to == null && (fy?.Current ?? true) && s.Flags.Count == 1;
                var key = file.ToLowerInvariant() + "|" + owner.ToLowerInvariant();
                if (known.TryGetValue(key, out var have))
                {
                    var i = list.IndexOf(have);
                    if (have.From == null && f0 != null && i >= 0) list[i] = known[key] = have with { From = f0, To = have.To ?? t0 };
                    continue;
                }
                if (files.Contains(file) || f0 == null) continue;
                // the same years as a flag of the same state on the pages: that flag under another file name
                if (flags.Any(f => f.Kind == FlagKind.National && f.Owner.Equals(owner, StringComparison.OrdinalIgnoreCase) && f.From == f0
                    && (f.To ?? (f.Current ? int.MaxValue : f.From)) == (current ? int.MaxValue : t0 ?? f0))) continue;
                files.Add(file);
                list.Add(new WikiFlag(country, file, f0, current ? null : t0, current, s == lin.Self ? "" : s.Label, "", FlagKind.National)
                { Owner = owner, Found = "Wikidata" });
            }
        }
        return list;
    }

    // "Flag of the United Kingdom (1-2).svg" listed for Southern Rhodesia: a file named after a country not in its history
    private static bool ForeignFile(string file, Lineage lin) => FlagRules.FileSubjects(file).Any(f =>
    {
        var n = FlagRules.NoYears(f.Subject).Trim();
        return n.Length > 1 && !lin.Judge(n).Ours && (FlagRules.Countries.Contains(FlagRules.Norm(n)) || FlagRules.LooksLikeState(n));
    });

    /// <summary>
    /// A copy of a flag in other proportions, colours or with a detail more, next to the plain one for the same years:
    /// "Flag of Greece (1970-1975, 3-2)", "Flag of Hungary (1915-1918; angels)", "Flag of Italy (1861-1946) crowned",
    /// "Flag of the Soviet Union (dark version)". Only the plain one stays (today's flag keeps its box's picture).
    /// </summary>
    private static List<WikiFlag> DropVersions(List<WikiFlag> flags)
    {
        var nat = Enumerable.Range(0, flags.Count).Where(i => flags[i].Kind == FlagKind.National).ToList();
        var words = flags.Select(f => FileWords(f.FileTitle)).ToList();
        var drop = new HashSet<int>();
        foreach (var i in nat)
            foreach (var j in nat)
            {
                var (a, b) = (flags[i], flags[j]);
                if (i == j || drop.Contains(i) || drop.Contains(j) || b.FromTopBox) continue;
                if (!a.Owner.Equals(b.Owner, StringComparison.OrdinalIgnoreCase) || !Overlap(Span(a), Span(b))) continue;
                var (wa, wb) = (words[i], words[j]);
                if (wb.IsProperSupersetOf(wa) || a.FromTopBox && wb.IsSubsetOf(wa)
                    || wb.Where(w => !IsNoise(w)).ToHashSet().SetEquals(wa.Where(w => !IsNoise(w))) && !wb.SetEquals(wa) && (Length(b) < Length(a) || a.FromTopBox)
                    // a form ("with Pashto subtext", "variant", "vertical") next to the plain flag of the same years
                    || FlagRules.IsForm(b.FileTitle) && !FlagRules.IsForm(a.FileTitle))
                    drop.Add(j);
            }
        // civil and state flags of the same years ("Civil flag of Iran (1964–1980)", "State flag of Iran (1964–1980)"): the
        // plain flag, else the state flag (with the arms) stays; the state may be named or not (Persia, Qajar Iran)
        foreach (var i in nat)
            foreach (var j in nat)
            {
                var (a, b) = (flags[i], flags[j]);
                if (i == j || drop.Contains(i) || drop.Contains(j) || b.FromTopBox || !Overlap(Span(a), Span(b))) continue;
                if (!(a.Owner.Equals(b.Owner, StringComparison.OrdinalIgnoreCase) || a.Owner.Length == 0 || b.Owner.Length == 0)) continue;
                if (FormRank(words[j]) > FormRank(words[i]) && words[j].Except(CivilState).ToHashSet().SetEquals(words[i].Except(CivilState))) drop.Add(j);
            }
        return flags.Where((_, i) => !drop.Contains(i)).ToList();
    }

    private static readonly string[] CivilState = ["civil", "state"];
    private static int FormRank(HashSet<string> w) => w.Contains("civil") ? 2 : w.Contains("state") ? 1 : 0;

    private static YearSpan Span(WikiFlag f) => new(f.From, f.To, f.Current);
    private static int Length(WikiFlag f) => (f.To ?? (f.Current ? DateTime.Now.Year : f.From ?? 0)) - (f.From ?? 0);
    // colour shades and proportions ("3-5" read as r3x5) tell versions apart, not flags
    private static bool IsNoise(string w) => VersionNoise.Contains(w) || Regex.IsMatch(w, @"^r\d+x\d+$");
    private static readonly HashSet<string> VersionNoise = new(StringComparer.OrdinalIgnoreCase)
        { "bright", "dark", "light", "colors", "colours", "color", "colour", "version", "shade", "variant", "alternate", "alternative" };
    private static readonly HashSet<string> FileStop = new(StringComparer.OrdinalIgnoreCase)
        { "of", "the", "and", "de", "del", "la", "le", "du", "des", "da", "di", "c", "ca", "century", "th", "st", "nd", "rd", "to", "until", "present",
          "january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "december",
          "jan", "feb", "mar", "apr", "jun", "jul", "aug", "sep", "sept", "oct", "nov", "dec" };

    // the words of a file name that tell flags apart: no years, dates or small words; proportions count ("3-2")
    private static HashSet<string> FileWords(string file)
    {
        var name = Regex.Replace(FlagRules.FileName(file), @"(?<![\d-])(\d{1,2})\s*[-–:]\s*(\d{1,2})(?![\d-])", " r$1x$2 ");
        var tokens = Regex.Split(FlagRules.Norm(name), @"[^\p{L}\p{N}]+").Where(w => w.Length > 0).ToArray();
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < tokens.Length; i++)
        {
            var w = tokens[i];
            if (FileStop.Contains(w) || Regex.IsMatch(w, @"^\d{3,4}s?$|^\d{1,2}(st|nd|rd|th)$|^[ivxl]+$")) continue;
            // a day of a month ("17 Jan 1929")
            if (Regex.IsMatch(w, @"^\d{1,2}$") && (i > 0 && Months.Contains(tokens[i - 1]) || i + 1 < tokens.Length && Months.Contains(tokens[i + 1]))) continue;
            set.Add(w);
        }
        return set;
    }

    private static readonly HashSet<string> Months = new(StringComparer.OrdinalIgnoreCase)
        { "january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "december",
          "jan", "feb", "mar", "apr", "jun", "jul", "aug", "sep", "sept", "oct", "nov", "dec" };

    /// <summary>Today's flag began at the first "Adopted" year after the flag before it ended (Germany: 1919, 1949, 1990 gives 1949).</summary>
    private static List<WikiFlag> StartOfToday(List<WikiFlag> flags) => flags.Select(f =>
    {
        if (!f.FromTopBox || f.From != null || f.AdoptedYears.Length == 0) return f;
        var before = flags.Where(o => o != f && o.Kind == FlagKind.National && o.Owner == f.Owner && !FlagRules.IsForm(o.FileTitle) && !(o.Current && o.To == null))
            .Select(o => o.To ?? o.From ?? int.MinValue).DefaultIfEmpty(int.MinValue).Max();
        var from = f.AdoptedYears.Where(y => y >= before).DefaultIfEmpty(f.AdoptedYears[^1]).Min();
        return f with { From = from };
    }).ToList();
}
