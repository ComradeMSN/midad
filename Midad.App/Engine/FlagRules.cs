using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Midad.Engine;

/// <summary>What a page section holds (per the user: national flags, political flags if asked, provinces if asked).</summary>
public enum SectionKind { Unknown, National, Political, Subdivision, Skip, Design }

/// <summary>A span of years: "1922–1953", "1984–present" (To null and Current), "1920" (From = To).</summary>
public readonly record struct YearSpan(int? From, int? To, bool Current);

/// <summary>
/// The words Wikipedia uses around flags, read as rules: which sections are national, political or provincial,
/// which uses are not a national flag (war flags, ensigns, standards ...), the state a flag belongs to ("Flag of X"),
/// and the years.
/// </summary>
public static class FlagRules
{
    private const RegexOptions IC = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant;

    // ---------------- sections ----------------

    private static readonly Regex SkipHeading = new(
        @"\b(see also|references|notes|sources|bibliography|further reading|external links|citations|footnotes|works cited|propos\w*|misattributed|fiction\w*|unofficial|house flags?|shipping|yacht\w*|sports?|sporting|olympic\w*|universit\w*|education\w*|scout\w*|youth|religio\w*|church\w*|vexillolog\w*|associations?|corporations?|compan(y|ies)|cultural|popular culture|construction|protocol|etiquette|display|half[- ]mast|flag[- ]flying|flag days?|legal|law|usage|unicode|emoji|similar|derivatives|variants?|vertical|hanging|miscellaneous|other|others|personal|diplomatic|maritime|ensigns?|naval|navy|military|army|air ?forces?|armed forces|police|law enforcement|gendarmerie|coast ?guard|border|customs|postal|railways?|fire|rescue|standards?|royal (flags?|standards?|family|banners?|house)|imperial family|imperial standards?|president\w*|heads? of state|vice[- ]president|government(al)? (flags?|departments?|agenc\w*|ensigns?|offices?|institutions?|bodies)|governmental|^government$|ministr\w*|departments? flags?|agenc\w*|judiciary|executive|civil (air )?ensigns?|merchant|pilot|commissioning|pennants?|jacks?|banners?|rank flags?|daimy\w*|indigenous|native|tribal|ethnic\w*|minorit\w*|criminal|cartels?|weather|signal\w*|crusader\w*|governors?|viceregal|lieutenant|ceremonial|service flags?|leaders?|monarchs?|non-governmental|organizational|intelligence|security|social|commercial|diaspor\w*|heritage|derived|inspired|influenced|comparison|pirates?|captured|trophies)\b",
        IC);
    private static readonly Regex PoliticalHeading = new(
        @"\b(politic\w*|part(y|ies)|movements?|opposition|rebels?|insurgen\w*|separatis\w*|resistance|organi[sz]ations?|militias?|factions?|groups?|secessionist|anti-|pro-|revolutionary groups?|revolutionary flags?|revolutionaries|rebellions?|uprisings?)\b",
        IC);
    private static readonly Regex SubdivisionHeading = new(
        @"\b(subdivisions?|subnational|sub-national|state flags of|states and|states of|states during|federal states|flags of [\w' -]+ states|provinc\w*|governorates?|regions|regional|oblasts?|krais?|prefectur\w*|cantons?|counties|districts?|municipal\w*|cities|city flags?|towns?|departments of|voivodeships?|länder|federal subjects|autonomous|territories|territorial|first-level|second-level|administrative|emirates|special administrative|homelands?|bantustans?|local|parishes|dependencies|overseas|union territor\w*|republics of|constituent|member states|subjects of|princely states?|pre-?colonial|native states?|sultanates|chiefdoms|petty kingdoms|city-states)\b",
        IC);
    private static readonly Regex PeoplesHeading = new(
        @"\b(ethnic\w*|minorit\w*|indigenous|native peoples?|tribal|peoples?\b(?!['’])|first nations|nationalities|religious groups?|ethnoreligious|cultural regions?|historical regions?|stateless)\b",
        IC);
    private static readonly Regex NationalHeading = new(
        @"^(national\b|national flags?|civil and state|state flags?$|current flags?$|flags of the [\w' -]+ federation|the flag$|flag$|state flag$|flags?( and (ensigns?|symbols?))?$)",
        IC);
    private static readonly Regex HistoryHeading = new(
        @"\b(histor\w*|former|evolution|timeline|chronolog\w*|origins?|past|old flags|previous|earlier)\b",
        IC);
    private static readonly Regex DesignHeading = new(
        @"\b(design|symbolism|meaning|colou?rs?|colou?r scheme|specifications?|dimensions|description|construction sheet|proportions)\b",
        IC);

    /// <summary>The first part of a heading: "Republic of Egypt (1953–1958) – Egyptian Free Officers movement" gives "Republic of Egypt (1953–1958)".</summary>
    public static string HeadPart(string heading) => Regex.Split(heading, @"\s+[–—]\s+|:\s+")[0].Trim();

    /// <summary>What one heading says, if anything.</summary>
    public static SectionKind HeadingKind(string heading)
    {
        var h = NoYears(HeadPart(heading)).Trim();
        if (h.Length == 0) return SectionKind.Unknown;
        h = Regex.Replace(h, @"\bUnited States\b", "US", RegexOptions.IgnoreCase);
        if (NationalHeading.IsMatch(h)) return SectionKind.National;
        // peoples and regions without a state of their own (per the user: the Druze flag, Occitania), with the provinces
        if (PeoplesHeading.IsMatch(h) && !PoliticalHeading.IsMatch(Regex.Replace(h, @"\bgroups?\b", "", RegexOptions.IgnoreCase))) return SectionKind.Subdivision;
        if (SkipHeading.IsMatch(h)) return SectionKind.Skip;
        if (PoliticalHeading.IsMatch(h)) return SectionKind.Political;
        if (SubdivisionHeading.IsMatch(h)) return SectionKind.Subdivision;
        if (HistoryHeading.IsMatch(h)) return SectionKind.National;
        if (DesignHeading.IsMatch(h)) return SectionKind.Design;
        return SectionKind.Unknown;
    }

    // ---------------- uses ----------------

    // a national flag, said outright (wins over "merchant", "ensign" said after it)
    private static readonly Regex NationalUse = new(
        @"\b(national flags?|national and merchant|national and state|civil and state flags?|state and civil flags?|civil flags?|national banner|nationalflagge|bundesflagge|national ensign)\b", IC);

    // not a national flag: war flags, ensigns, standards, offices, forces, parties
    private static readonly Regex OtherUse = new(
        @"\b(war\b(?!\s+of\b)|naval|navy|ensigns?|jacks?|pennants?|standards?|president\w*|vice[- ]president|prime minister|chancellor|royal|king's|queen's|crown prince|emperor's|empress|prince's|princess|regent's|imperial standard|governors?\b|governor-general|viceroy\w*|military|army|air ?force|armed forces|marines?|coast ?guard|police|gendarmerie|customs|postal|post\b(?!-)|pilot|yacht|admiral\w*|generals?|officers?|commanders?|ministers?|ministry|service flag|merchant|colonial|party|youth|organi[sz]ation|personal|rank|masthead|construction|battle|regiment\w*|corps|division|brigade|battalion|squadron|fleet|guards?|bodyguard|troops?|border|boats?|ships?|vessels?|order of|knights?|fraternit\w*|lodge|club|company|bank|railway|airline|olympic|sports?|team|school|college|university|church|diocese|monaster\w*|bishop\w*|archbishop\w*|patriarch\w*|caliph's|sultan's|emir's|shah's|khan's|tsar's|kaiser's|banners? of|swallowtail|car flag|aircraft|airplane|flight|masonic|ethnic|tribal|minority|signal|mine sweeping|scouts?|guides|(?:re)?unification flag|court|judiciary|tribunal|supreme|fire|firefighters?|rescue|electricity|transport|shipping|chartering|airways|airlines?|aviation|telecom\w*|broadcast\w*|petroleum|pioneers|captured|trophy|diaspora|heritage|irregulars|revolutionaries|partisans?|partigian\w*|brigat\w*|legion\w*|volunteers|militias?|resident|commissioner|consul\w*|ambassador\w*|envoy|united nations|estandart\w*|étendard|(?:king|queen|emperor|empress|kaiser|tsar|czar|shah|khedive|emir|prince|princess|regent|monarch)s? of)\b"
        + @"|(kriegs|dienst|handels|kolonial|standarte|gösch|polizei|kriegsmarine|luftwaffe|wehrmacht|schutzstaffel|sturmabteilung|seedienst|zollflagge|lotsen|kommando|nskk|nsdap|hitlerjugend|reichsflotte)",
        IC);

    // forms of a flag said in words: hanging, vertical, variant ...
    private static readonly Regex FormUse = new(@"\b(hanging|vertical|variant|alternative|alternate|unofficial|propos\w*|reverse|obverse|never used|not used|unused|draft|design by|bannerflagge)\b", IC);

    /// <summary>
    /// True when the words say this is not a national flag: a war flag, an ensign, a standard, a hanging or unofficial
    /// form ... "National flag and ensign" is national (said first); "State flag and ensign, war flag" is not.
    /// </summary>
    public static bool IsNotNational(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (FormUse.IsMatch(text)) return true;
        var o = OtherUse.Match(text);
        if (!o.Success) return false;
        var n = NationalUse.Match(text);
        return !(n.Success && n.Index <= o.Index);
    }

    /// <summary>True when the words say this is the national flag.</summary>
    public static bool IsNationalUse(string text) => NationalUse.IsMatch(text);

    /// <summary>Kept for the library and older callers: not a national flag by its words.</summary>
    public static bool IsOtherUse(string text) => IsNotNational(text);

    // forms of a flag in a file name: "Flag of Germany (state).svg", "(civil)", "(RGB)", "3-2 aspect ratio"
    private static readonly Regex FileForm = new(
        @"\((?:state|civil|war|naval|variant|alt\w*|unoff\w*|hanging|vertical|rgb|cmyk|official colou?rs|pantone|reverse|obverse|bordered|with border|construction|textile|converted|physical version|with\b[^)]*|\d|\d{1,2}[-–:]\d{1,2}[\w -]*ratio\w*)\)|\b(aspect ratio|ratio \d|variant|alternative|alternate|vertical|hanging|unofficial|without|with|cut out)\b",
        IC);

    /// <summary>A form of a flag rather than the flag (state flag, civil flag, other proportions, vertical ...).</summary>
    public static bool IsForm(string file) => FileForm.IsMatch(FileName(file));

    // pictures that are not flags at all
    private static readonly Regex NotAFlag = new(
        @"^(FIAV|IFIS|Symbol |Commons-logo|Question book|Wiki|Edit-clear|Ambox|Portal|Crystal|Nuvola|Text document|Folder Hexagonal|Increase|Decrease|Steady|Red pog|Blue pog|Flag map|Flags of |Lock-|OOjs|Padlock|Merge|Speakerlink|Sound|Loudspeaker|Gnome|P vip|Searchtool|Disambig|Information|Map of|Location|Locator|Emblem|Coat of arms|Seal of)|construction|dimensions|\bsheet\b|specification(?![\w\s-]*\))|Fictitious|Fictional|Fantasy|Hypothetical|Sketch|Raising a Flag|barcode|Coat of arms|Coat-of-arms|Emblem of|\bCOA\b|Seal of|\blogo\b|\bmap\b|orthographic|\bproposal\b|\bproposed\b|\bdraft\b|\.(jpe?g|gif|tiff?|webm|ogg|ogv|mp3|mp4|pdf)$",
        IC);

    /// <summary>Icons, maps, coats of arms, photos, proposals: not flags.</summary>
    public static bool NotAFlagFile(string file) => NotAFlag.IsMatch(FileName(file) + Path.GetExtension(file));

    // ---------------- subjects ("Flag of X") ----------------

    private static readonly Regex FlagWordStart = new(
        @"^(?:(?<type>[\p{L}'’ -]{0,40}?)\s+)?(?:flags?|flagge|drapeau|bandera|bandeira|bandiera|vlag|flaga|zastava|vlajka|lippu|flagg|banner|ensign)\s+(?:(?:of|de|del|de la|du|des|da|do|di|della|dello|van|von|der|af|för|för)\s+)?(?:(?:the|la|le|les|l'|el|il|lo|die|das)\s+)?(?<s>[^(),;]+?)\s*(?:\((?<p>[^)]*)\)(?:\s+(?<t>[\p{L}' -]{1,30}))?)?\s*$",
        IC);
    private static readonly Regex FlagWordEnd = new(@"^(?<s>[\p{L}'’. -]{3,60}?)\s+(?:flag|banner)$", IC);

    /// <summary>The file name without "File:", extension and underscores.</summary>
    public static string FileName(string file)
    {
        var f = file.Replace('_', ' ');
        if (f.StartsWith("File:", StringComparison.OrdinalIgnoreCase)) f = f[5..];
        return Regex.Replace(f, @"\.(svg|png|gif|jpe?g|tiff?|webp)$", "", RegexOptions.IgnoreCase).Trim();
    }

    /// <summary>
    /// The states a file name names, each with the words in brackets after it:
    /// "Flag of the United Arab Republic (1958–1971), Flag of Syria (1980–2024)" gives both;
    /// "Flagge Königreich Württemberg" gives "Königreich Württemberg"; "Mameluke Flag" gives "Mameluke".
    /// </summary>
    public static List<(string Subject, string Brackets, string Type)> FileSubjects(string file)
    {
        var name = Regex.Replace(FileName(file), @"\b(\d{4})-\d{2}(-\d{2})?\b", "$1");
        var list = new List<(string, string, string)>();
        foreach (var part in Regex.Split(name, @",\s*(?=(?:flags?|flagge|drapeau|bandera|bandeira|bandiera|vlag|flaga)\s)", RegexOptions.IgnoreCase))
        {
            var p = part.Trim();
            if (FlagWordStart.Match(p) is { Success: true } m)
            {
                var s = Regex.Replace(m.Groups["s"].Value, @"\s+-\s+.*$|\s+\d{3,4}.*$|\s+\d+(st|nd|rd|th) century.*$", "", RegexOptions.IgnoreCase).Trim();
                var brackets = (m.Groups["p"].Value + " " + m.Groups["t"].Value).Trim();
                if (s.Length >= 2) list.Add((s, brackets, m.Groups["type"].Value.Trim()));
            }
            else if (FlagWordEnd.Match(p) is { Success: true } e) list.Add((e.Groups["s"].Value.Trim(), "", ""));
        }
        return list;
    }

    private static readonly Regex FlagOfText = new(
        @"(?<type>\b[\p{L}'’-]+\s+)?(?:flags?|banner|ensign|standard|colou?rs)\s+(?:(?:used|adopted|flown)\s+)?(?:of|in|by|for)\s+(?:the\s+)?(?<s>[\p{L}\d'’. -]{2,80}?)(?=\s*(?:\(|\)|,|;|:|\.(?:\s|$)|\s+(?:as|during|under|in|from|and the|and co|used|adopted|with|until|between|after|before|following|introduced|since|when|while|which|that|is|was|were|has|had|by|to|on|according|depicted|shown|based|attributed|reconstructed|possibly|probably|believed|claimed|reportedly|described)\b|\s+[–—-]\s|$))",
        IC);

    /// <summary>The state in "Flag of the Kingdom of Egypt and ...", "Flag used in the Egyptian Eyalet (1793–1844)".</summary>
    public static (string Subject, string Type)? TextSubject(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = FlagOfText.Match(text);
        if (!m.Success) return null;
        var s = m.Groups["s"].Value.Trim().TrimEnd('.', ' ');
        s = Regex.Replace(s, @"^(?:the|self-declared|independent|so-called)\s+", "", RegexOptions.IgnoreCase);
        return s.Length >= 2 ? (s, m.Groups["type"].Value.Trim()) : null;
    }

    // ---------------- years ----------------

    private static readonly Regex Range = new(
        @"(?<a>\b1[0-9]{3}|\b20[0-9]{2}|\?)\s*(?:–|—|-|−|to|until|till)\s*(?:(?:c\.|ca\.|circa)\s*)?(?:(?:[0-9]{1,2}\s+)?(?:[A-Z][a-z]+\.?\s+)?(?:[0-9]{1,2},?\s+)?)?(?<b>1[0-9]{3}\b|20[0-9]{2}\b|present|today|now|current|\?)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex OpenEnd = new(@"(?<a>\b1[0-9]{3}|\b20[0-9]{2})\s*(?:–|—|-|−)\s*(?:\)|$|;|,)|\b(?:since|from|adopted(?: on)?|in use since|introduced(?: in)?)\s+(?:[0-9]{1,2}\s+)?(?:[A-Z][a-z]+\s+)?(?:[0-9]{1,2},?\s+)?(?<a>1[0-9]{3}|20[0-9]{2})\b", RegexOptions.Compiled);
    private static readonly Regex Until = new(@"\b(?:until|till|before)\s+(?<b>1[0-9]{3}|20[0-9]{2})\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex OneYear = new(@"(?<![0-9])(?<y>1[5-9][0-9]{2}|20[0-9]{2})(?![0-9])", RegexOptions.Compiled);

    /// <summary>
    /// Every span of years in the words: "1919–1952 2003–2011 1978–present" gives three; "8 March – 24 July 1920"
    /// gives 1920; "?–1953" ends in 1953; a lone year counts only when asked (a Date cell).
    /// </summary>
    public static List<YearSpan> Spans(string text, bool loneYear = false)
    {
        var list = new List<YearSpan>();
        if (string.IsNullOrWhiteSpace(text)) return list;
        text = Regex.Replace(text, @"\b(\d{4})-\d{2}-\d{2}\b", "$1");
        var used = new List<(int, int)>();
        foreach (Match m in Range.Matches(text))
        {
            int? a = int.TryParse(m.Groups["a"].Value, out var av) ? av : null;
            var bs = m.Groups["b"].Value.ToLowerInvariant();
            var current = bs is "present" or "today" or "now" or "current";
            int? b = int.TryParse(bs, out var bv) ? bv : null;
            if (a == null && b == null) continue;
            if (a != null && b != null && b < a) (a, b) = (b, a);
            list.Add(new YearSpan(a, current ? null : b, current));
            used.Add((m.Index, m.Index + m.Length));
        }
        foreach (Match m in OpenEnd.Matches(text))
        {
            if (used.Any(u => m.Index < u.Item2 && m.Index + m.Length > u.Item1)) continue;
            list.Add(new YearSpan(int.Parse(m.Groups["a"].Value), null, true));
            used.Add((m.Index, m.Index + m.Length));
        }
        foreach (Match m in Until.Matches(text))
        {
            if (used.Any(u => m.Index < u.Item2 && m.Index + m.Length > u.Item1)) continue;
            list.Add(new YearSpan(null, int.Parse(m.Groups["b"].Value), false));
            used.Add((m.Index, m.Index + m.Length));
        }
        if (list.Count == 0 && loneYear)
        {
            var ys = OneYear.Matches(text).Select(m => int.Parse(m.Groups["y"].Value)).Distinct().ToList();
            if (ys.Count == 1) list.Add(new YearSpan(ys[0], ys[0], false));
        }
        return list;
    }

    /// <summary>One span covering them all (earliest start, latest end, current if any is).</summary>
    public static YearSpan? Hull(List<YearSpan> spans)
    {
        if (spans.Count == 0) return null;
        var from = spans.Where(s => s.From != null).Select(s => s.From).DefaultIfEmpty(null).Min();
        var current = spans.Any(s => s.Current);
        var to = current ? null : spans.Where(s => s.To != null).Select(s => s.To).DefaultIfEmpty(null).Max();
        return new YearSpan(from, to, current);
    }

    public static string NoYears(string s) => Regex.Replace(s, @"\(?\s*(?:c\.\s*)?\b(1[0-9]{3}|20[0-9]{2}|\?)\s*(?:(?:–|—|-|−|to|until)\s*(?:1[0-9]{3}|20[0-9]{2}|present|today|now|\?))?\s*\)?", " ").Replace("()", "").Trim(' ', ':', '–', '-', ',');

    // ---------------- names ----------------

    /// <summary>Lower case, no accents, no "the", apostrophes and dashes as spaces: for comparing names.</summary>
    public static string Norm(string s)
    {
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var ch in d)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(ch is '\'' or '’' or 'ʼ' or '`' or 'ʻ' ? "" : ch is '-' or '–' or '—' or '_' or '.' or ',' ? " " : char.ToLowerInvariant(ch));
        }
        var t = Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
        return Regex.Replace(t, @"^the ", "");
    }

    /// <summary>Words that name a kind of government or a period, not a different country ("Kingdom of Egypt" is Egypt).</summary>
    public static readonly HashSet<string> RegimeWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "kingdom", "republic", "empire", "state", "states", "federation", "confederation", "commonwealth", "union", "united", "duchy", "grand", "principality",
        "sultanate", "emirate", "caliphate", "khedivate", "khanate", "dominion", "mandate", "mandatory", "protectorate", "colony", "realm", "tsardom", "reich",
        "eyalet", "vilayet", "government", "provisional", "transitional", "interim", "revolutionary", "revolution", "military", "council", "administration",
        "authority", "regime", "dynasty", "monarchy", "free", "democratic", "people's", "peoples", "socialist", "islamic", "arab", "federal", "national",
        "imperial", "royal", "nazi", "weimar", "fascist", "communist", "first", "second", "third", "fourth", "fifth", "sixth", "seventh", "new",
        "greater", "independent", "self", "declared", "of", "and", "the", "in", "under", "with", "for", "a", "an", "flag", "flags", "period", "era", "rule",
        "modern", "early", "late", "current", "present", "official", "co", "de", "facto", "jure", "civil", "1st", "2nd", "3rd", "4th", "5th", "6th",
        "restored", "restoration", "puppet", "client", "rump", "liberated", "unity", "pre", "post", "medieval", "ancient", "classical", "social",
        "federative", "federated",
    };

    /// <summary>Who ruled a place, said as an adjective ("Ottoman Egypt", "French Mandate for Syria" are still Egypt, Syria).</summary>
    public static readonly HashSet<string> RulerWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "ottoman", "french", "british", "italian", "spanish", "portuguese", "dutch", "belgian", "german", "japanese", "american", "russian", "soviet",
        "mamluk", "egyptian", "persian", "turkish", "austrian", "hungarian", "habsburg", "occupied", "occupation", "anglo", "allied",
    };

    public static bool IsRegimeWord(string w) => RegimeWords.Contains(w) || w.EndsWith("ist", StringComparison.Ordinal) || w.EndsWith("ism", StringComparison.Ordinal) || Regex.IsMatch(w, @"^\d+$");

    /// <summary>The words of a name that tell states apart ("East Germany" gives east, germany; "Kingdom of Egypt" gives egypt).</summary>
    public static string[] NameWords(string s) => Norm(NoYears(s)).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !IsRegimeWord(w) && w.Length >= 2).ToArray();

    private static readonly string[] Endings = ["n", "an", "ian", "ean", "ese", "i", "ish", "ic", "ine", "ite", "er", "y", "s", "es", "istan", "land", "ns"];

    /// <summary>Same word or a demonym of it: "Egyptian" and "Egypt", "Iraqi" and "Iraq", "Afghan" and "Afghanistan" (not Austria and Australia).</summary>
    public static bool SameWord(string a, string b)
    {
        if (a == b) return true;
        if (a.Length > b.Length) (a, b) = (b, a);
        return a.Length >= 4 && b.StartsWith(a, StringComparison.Ordinal) && Endings.Contains(b[a.Length..]);
    }

    /// <summary>Countries by their usual short English names (and a few old ones): a file named after one of them is that country's flag.</summary>
    public static readonly HashSet<string> Countries = new(StringComparer.OrdinalIgnoreCase)
    {
        "afghanistan", "albania", "algeria", "andorra", "angola", "antigua and barbuda", "argentina", "armenia", "australia", "austria", "azerbaijan", "bahamas",
        "bahrain", "bangladesh", "barbados", "belarus", "belgium", "belize", "benin", "bhutan", "bolivia", "bosnia and herzegovina", "botswana", "brazil",
        "brunei", "bulgaria", "burkina faso", "burundi", "cambodia", "cameroon", "canada", "cape verde", "central african republic", "chad", "chile", "china",
        "colombia", "comoros", "congo", "costa rica", "croatia", "cuba", "cyprus", "czech republic", "czechia", "denmark", "djibouti", "dominica",
        "dominican republic", "ecuador", "egypt", "el salvador", "equatorial guinea", "eritrea", "estonia", "eswatini", "ethiopia", "fiji", "finland", "france",
        "gabon", "gambia", "georgia", "germany", "ghana", "greece", "grenada", "guatemala", "guinea", "guinea bissau", "guyana", "haiti", "honduras", "hungary",
        "iceland", "india", "indonesia", "iran", "iraq", "ireland", "israel", "italy", "ivory coast", "jamaica", "japan", "jordan", "kazakhstan", "kenya",
        "kiribati", "kosovo", "kuwait", "kyrgyzstan", "laos", "latvia", "lebanon", "lesotho", "liberia", "libya", "liechtenstein", "lithuania", "luxembourg",
        "madagascar", "malawi", "malaysia", "maldives", "mali", "malta", "marshall islands", "mauritania", "mauritius", "mexico", "micronesia", "moldova",
        "monaco", "mongolia", "montenegro", "morocco", "mozambique", "myanmar", "burma", "namibia", "nauru", "nepal", "netherlands", "new zealand", "nicaragua",
        "niger", "nigeria", "north korea", "north macedonia", "norway", "oman", "pakistan", "palau", "palestine", "panama", "papua new guinea", "paraguay", "peru",
        "philippines", "poland", "portugal", "qatar", "romania", "russia", "rwanda", "saint kitts and nevis", "saint lucia", "saint vincent and the grenadines",
        "samoa", "san marino", "sao tome and principe", "saudi arabia", "senegal", "serbia", "seychelles", "sierra leone", "singapore", "slovakia", "slovenia",
        "solomon islands", "somalia", "south africa", "south korea", "south sudan", "spain", "sri lanka", "sudan", "suriname", "sweden", "switzerland", "syria",
        "taiwan", "tajikistan", "tanzania", "thailand", "east timor", "timor leste", "togo", "tonga", "trinidad and tobago", "tunisia", "turkey", "turkiye",
        "turkmenistan", "tuvalu", "uganda", "ukraine", "united arab emirates", "united kingdom", "great britain", "britain", "england", "scotland", "wales",
        "united states", "united states of america", "uruguay", "uzbekistan", "vanuatu", "vatican city", "venezuela", "vietnam", "yemen", "zambia", "zimbabwe",
        "persia", "siam", "ceylon", "zaire", "rhodesia", "yugoslavia", "czechoslovakia", "austria hungary", "soviet union",
        "ussr", "ottoman empire", "russian empire", "german empire", "british empire", "holy roman empire", "mughal empire", "qing", "manchukuo", "hejaz",
        "free france", "vichy france", "east germany", "west germany", "north vietnam", "south vietnam", "north yemen", "south yemen", "abyssinia", "tanganyika", "zanzibar", "dahomey", "upper volta", "gold coast", "bechuanaland", "basutoland", "nyasaland",
    };

    // words of a state's form, never a person's name ("Kingdom of Hungary", "Regency of Algiers", "Crown of Aragon")
    private static readonly Regex StateForm = new(
        @"^(kingdom|republic|empire|state|states|federation|confederation|confederacy|commonwealth|union|duchy|archduchy|principality|sultanate|emirate|caliphate|khedivate|khanate|khaganate|dominion|mandate|protectorate|colony|realm|tsardom|reich|eyalet|vilayet|pashalik|sanjak|beylik|beylerbeylik|mutasarrifate|government|council|regency|crown|county|despotate|electorate|margraviate|landgraviate|bishopric|archbishopric|banate|voivodeship|hetmanate|imamate|sheikhdom|governorate|viceroyalty|captaincy|territory|territories|province|city|town|island|islands|isle|lordship|barony|marquisate|viscounty|seigneury|shogunate|kingdoms|republics|land|coast|march|dynasty|house|order|bank|court|church|army|navy|league|assembly|congress|parliament|committee|free|grand|united|great|greater|new|old|upper|lower|north|south|east|west|central|flag|flags)$",
        IC);
    private static readonly Regex RulerTitle = new(
        @"\b(shah|khan|amir|emir|sultan|bey|pasha|king|queen|tsar|czar|emperor|empress|kaiser|khedive|caliph|maharajah?|rajah?|nawab|nizam|negus|mikado|shogun|daimyo|prince|princess|duke|duchess|count|countess|lord|sir|marshal|pope|patriarch)\b",
        IC);
    private static readonly Regex Statelike = new(@"\b(kingdom|sultanate|emirate|khanate|khaganate|empire|caliphate|principality|duchy|archduchy|county|state|republic|dynasty|regency|crown|eyalet|bishopric|electorate|margraviate|tsardom|shogunate|realm|beylik)\b", IC);

    /// <summary>
    /// A person's name, not a state's: "Louis II of Hungary", "Pedro II of Brazil", "Sigismund of Hungary", "Nadir Shah",
    /// "Agha Mohammad Khan" (a ruler's own banner, not the country's flag).
    /// </summary>
    public static bool IsPerson(string name)
    {
        var n = NoYears(name).Trim();
        var m = Regex.Match(n, @"^(?<first>\p{Lu}[\p{L}'’-]+)(?:\s+(?<num>[IVXL]+))?\s+of\s+(?:the\s+)?\p{Lu}");
        if (m.Success && !StateForm.IsMatch(m.Groups["first"].Value)) return true;
        return RulerTitle.IsMatch(n) && !Statelike.IsMatch(n);
    }

    // words of a body that is no state: a court, a company, a service, a club ("Supreme Court of India", "Vietnam Electricity", "Air Vietnam")
    private static readonly Regex OrgWords = new(
        @"\b(court|supreme|judiciary|tribunal|fire|rescue|electricity|power company|energy|transport|shipping|chartering|sea transport|air|airways|airlines?|aviation|railways?|postal|telecom\w*|broadcast\w*|television|radio|petroleum|oil company|mining|steel|company|corporation|enterprise|group|holding|bank|insurance|pioneers?|young|youth|students?|scouts?|league|association|society|club|institute|academy|university|college|school|church|mission|party|front|movement|army|navy|forces?|guard|police|legion|brigades?|militia|commerce|red cross|red crescent|olympic|football|sports?|team|museum|heritage|diaspora)\b",
        IC);

    /// <summary>A body that is no state, though named after the country ("Supreme Court of Canada", "China Fire and Rescue").</summary>
    public static bool IsOrganisation(string name) => OrgWords.IsMatch(NoYears(name));

    // the countries' old names in the list (states of their own before, often in a country's history)
    private static readonly HashSet<string> OldCountries = new(StringComparer.OrdinalIgnoreCase)
    {
        "persia", "siam", "ceylon", "zaire", "rhodesia", "yugoslavia", "czechoslovakia", "austria hungary", "soviet union", "ussr", "ottoman empire",
        "russian empire", "german empire", "british empire", "holy roman empire", "mughal empire", "qing", "manchukuo", "hejaz", "free france",
        "vichy france", "abyssinia", "tanganyika", "zanzibar", "dahomey", "upper volta", "gold coast", "bechuanaland", "basutoland", "nyasaland",
        "burma", "east germany", "west germany", "north vietnam", "south vietnam", "north yemen", "south yemen",
    };

    /// <summary>A country of today by its usual name ("United Kingdom", "Italy"), not an old one ("Persia", "Hejaz").</summary>
    public static bool IsCurrentCountry(string name)
    {
        var n = Norm(NoYears(name));
        return Countries.Contains(n) && !OldCountries.Contains(n);
    }

    /// <summary>A country by its usual name, or a name that says it is a state ("... Empire", "Kingdom of ...").</summary>
    public static bool LooksLikeState(string name)
    {
        var n = Norm(NoYears(name));
        if (Countries.Contains(n)) return true;
        return Regex.IsMatch(n, @"\b(kingdom|republic|empire|state|states|federation|confederation|commonwealth|union|sultanate|emirate|caliphate|khanate|khedivate|dominion|mandate|protectorate|colony|realm|tsardom|reich|principality|duchy|shogunate)\b");
    }
}
