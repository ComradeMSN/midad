using System.Text.RegularExpressions;

namespace Midad.Engine;

/// <summary>Where on a page a picture was found.</summary>
public enum ItemFrom { Infobox, Table, Gallery, Thumb, Inline }

/// <summary>
/// One picture on a Wikipedia page with what the page says about it: the headings above it, its caption, and in a table
/// its row's Date / Use / Description cells (per the user: the "List of ... flags" tables say what each flag was).
/// </summary>
public sealed record PageItem(string File, string ThumbUrl, int Width, string[] Path, ItemFrom From, string Caption)
{
    public string Date { get; init; } = "";
    public string Use { get; init; } = "";
    public string Description { get; init; } = "";
    /// <summary>The row's "State" / "Name" cell, when the table has one.</summary>
    public string Subject { get; init; } = "";
    /// <summary>FIAV use codes next to it ("111111" = civil, state and war use on land and sea).</summary>
    public string Fiav { get; init; } = "";
    public int Order { get; init; }
    /// <summary>For a picture in an infobox: which infobox on the page (0 = the first) and its place in it (0 = the first picture).</summary>
    public int Box { get; init; } = -1;
    public int BoxIndex { get; init; } = -1;
    public string Heading => Path.Length > 0 ? Path[^1] : "";
    public string AllText => $"{Caption} {Date} {Use} {Description} {Subject}";
}

/// <summary>A "Main article: ..." or "Further information: ..." link and the headings above it.</summary>
public sealed record PageLink(string[] Path, string Title, string Kind);

/// <summary>Reads a Wikipedia page (action=parse HTML) into its pictures, section by section.</summary>
public static class FlagPage
{
    public static (List<PageItem> Items, List<PageLink> Links) Read(string html)
    {
        var root = HNode.Parse(html);
        var reader = new Reader();
        reader.Walk(root);
        return (reader.Items, reader.Links);
    }

    private sealed class Reader
    {
        public readonly List<PageItem> Items = new();
        public readonly List<PageLink> Links = new();
        private readonly string[] _path = new string[6];
        private int _order, _boxes;

        private string[] Path => _path.Skip(2).Take(4).Where(p => !string.IsNullOrEmpty(p)).ToArray();

        public void Walk(HNode n)
        {
            foreach (var k in n.Kids)
            {
                if (k.IsText) continue;
                if (k.Tag is "h2" or "h3" or "h4" or "h5")
                {
                    var lv = k.Tag[1] - '0';
                    _path[lv] = k.InnerText();
                    for (var i = lv + 1; i < _path.Length; i++) _path[i] = "";
                    continue;
                }
                if (k.Tag is "style" or "script") continue;
                if (k.HasClass("navbox") || k.HasClass("sidebar") || k.HasClass("reflist") || k.HasClass("references") || k.HasClass("sistersitebox") || k.HasClass("metadata") || k.HasClass("ambox") || k.HasClass("side-box")) continue;
                if (k.HasClass("hatnote") || k.Attr("role") == "note") { Hatnote(k); continue; }
                if (k.Tag == "table" && k.HasClass("infobox")) { Infobox(k); continue; }
                if (k.Tag == "table") { if (!Table(k)) Walk(k); continue; }
                if (k.Tag == "ul" && k.HasClass("gallery")) { Gallery(k); continue; }
                if (k.Tag == "figure") { Figure(k); continue; }
                if (k.Tag == "div" && k.HasClass("thumb")) { Thumb(k); continue; }
                if (k.Tag == "a" && k.Attr("href").StartsWith("/wiki/File:")) { Inline(k); continue; }
                Walk(k);
            }
        }

        private void Hatnote(HNode n)
        {
            var text = n.InnerText();
            var kind = Regex.Match(text, @"^(Main articles?|Further information|See also|Details|More information)", RegexOptions.IgnoreCase) is { Success: true } m ? m.Value : "";
            if (kind.Length == 0) return;
            foreach (var a in n.Elements("a"))
            {
                var href = a.Attr("href");
                if (!href.StartsWith("/wiki/") || href.Contains(':')) continue;
                var title = Uri.UnescapeDataString(href[6..].Split('#')[0]).Replace('_', ' ');
                if (title.Length > 0) Links.Add(new PageLink(Path, title, kind));
            }
        }

        // ---- pictures ----

        private static (string File, string Thumb, int Width)? Image(HNode a)
        {
            var href = a.Attr("href");
            if (!href.StartsWith("/wiki/File:")) return null;
            var img = a.Elements("img").FirstOrDefault();
            if (img == null) return null;
            var file = Uri.UnescapeDataString(href[11..]).Replace('_', ' ');
            var src = img.Attr("src");
            if (src.StartsWith("//")) src = "https:" + src;
            int.TryParse(img.Attr("width"), out var w);
            return (file, src, w);
        }

        private static IEnumerable<(string File, string Thumb, int Width)> Images(HNode n) =>
            n.Elements("a").Select(Image).Where(i => i != null).Select(i => i!.Value);

        private static bool IsFiav(string file) => file.StartsWith("FIAV", StringComparison.OrdinalIgnoreCase);
        private static string FiavOf(HNode n) => string.Join(" ", Images(n).Where(i => IsFiav(i.File)).Select(i => Regex.Match(i.File, @"FIAV[ _](\w+)").Groups[1].Value));

        private void Add(string file, string thumb, int width, ItemFrom from, string caption, string date = "", string use = "", string desc = "", string subject = "", string fiav = "", int box = -1, int boxIndex = -1)
        {
            if (IsFiav(file) || width is > 0 and < 30) return; // use symbols and small flag icons in the text
            Items.Add(new PageItem(file, thumb, width, Path, from, caption.Trim())
            { Date = date.Trim(), Use = use.Trim(), Description = desc.Trim(), Subject = subject.Trim(), Fiav = fiav, Order = _order++, Box = box, BoxIndex = boxIndex });
        }

        private void Inline(HNode a)
        {
            if (Image(a) is not { } i || i.Width < 60) return;
            Add(i.File, i.Thumb, i.Width, ItemFrom.Inline, a.Attr("title"));
        }

        private void Figure(HNode n)
        {
            var cap = n.Elements("figcaption").FirstOrDefault()?.InnerText() ?? "";
            foreach (var i in Images(n)) Add(i.File, i.Thumb, i.Width, ItemFrom.Thumb, cap);
        }

        private void Thumb(HNode n)
        {
            // {{Multiple image}}: each picture with its own caption, the shared caption under them
            var singles = n.Descendants().Where(d => d.HasClass("tsingle")).ToList();
            var shared = n.Descendants().Where(d => d.HasClass("thumbcaption") && d.Parent?.HasClass("tsingle") != true).Select(d => d.InnerText()).LastOrDefault() ?? "";
            if (singles.Count == 0)
            {
                foreach (var i in Images(n)) Add(i.File, i.Thumb, i.Width, ItemFrom.Thumb, shared);
                return;
            }
            foreach (var s in singles)
            {
                var own = s.Descendants().Where(d => d.HasClass("thumbcaption")).Select(d => d.InnerText()).FirstOrDefault() ?? "";
                foreach (var i in Images(s)) Add(i.File, i.Thumb, i.Width, ItemFrom.Thumb, own.Length > 0 ? own : shared, desc: own.Length > 0 ? shared : "");
            }
        }

        private void Gallery(HNode n)
        {
            var title = n.Descendants().FirstOrDefault(d => d.HasClass("gallerycaption"))?.InnerText() ?? "";
            foreach (var box in n.Descendants().Where(d => d.HasClass("gallerybox")))
            {
                var cap = box.Descendants().FirstOrDefault(d => d.HasClass("gallerytext"))?.InnerText() ?? "";
                foreach (var i in Images(box)) Add(i.File, i.Thumb, i.Width, ItemFrom.Gallery, cap, desc: title);
            }
        }

        private void Infobox(HNode t)
        {
            // rows: a title row (th spanning the box), a picture row, then labelled rows (Use, Adopted, Design ...)
            string header = "";
            var pending = new List<(string File, string Thumb, int Width, string Header)>();
            string date = "", use = "", desc = "", fiav = "";
            var box = _boxes++;
            var index = 0;
            void Flush()
            {
                foreach (var p in pending) Add(p.File, p.Thumb, p.Width, ItemFrom.Infobox, p.Header, date, use, desc, fiav: fiav, box: box, boxIndex: index++);
                pending.Clear(); date = use = desc = fiav = "";
            }
            foreach (var tr in Rows(t))
            {
                var cells = tr.Kids.Where(c => c.Tag is "th" or "td").ToList();
                var pics = Images(tr).Where(i => !IsFiav(i.File) && i.Width >= 60).ToList();
                if (pics.Count > 0)
                {
                    Flush();
                    foreach (var p in pics) pending.Add((p.File, p.Thumb, p.Width, header));
                    var cap = tr.Descendants().FirstOrDefault(d => d.HasClass("infobox-caption"))?.InnerText();
                    if (!string.IsNullOrEmpty(cap)) desc = cap;
                    continue;
                }
                if (cells.Count == 1 && cells[0].Tag == "th") { if (pending.Count > 0) Flush(); header = cells[0].InnerText(); continue; }
                if (cells.Count >= 2)
                {
                    var label = cells[0].InnerText().ToLowerInvariant();
                    var value = cells[^1].InnerText();
                    if (Regex.IsMatch(label, @"^(adopted|in use|used|date|since|period)")) date = value;
                    else if (Regex.IsMatch(label, @"^use")) { use = value; fiav = FiavOf(cells[^1]); }
                    else if (Regex.IsMatch(label, @"^design")) desc = value;
                }
            }
            Flush();
        }

        // the rows of this table, not of tables inside it
        private static IEnumerable<HNode> Rows(HNode table)
        {
            foreach (var k in table.Kids)
            {
                if (k.Tag == "tr") yield return k;
                else if (k.Tag is "tbody" or "thead" or "tfoot") foreach (var r in k.Kids.Where(r => r.Tag == "tr")) yield return r;
            }
        }

        private static readonly Regex FlagCol = new(@"^(flag|image|picture|banner|design|ensign|standard|symbol|emblem|obverse)", RegexOptions.IgnoreCase);
        private static readonly Regex DateCol = new(@"date|year|period|used|duration|adopted|time|since|in use|era", RegexOptions.IgnoreCase);
        private static readonly Regex UseCol = new(@"^(use|usage|type|purpose|kind|function|role)", RegexOptions.IgnoreCase);
        private static readonly Regex DescCol = new(@"desc|note|remark|meaning|detail|explanation|caption|comment|information|significance", RegexOptions.IgnoreCase);
        private static readonly Regex NameCol = new(@"^(state|country|entity|name|nation|polity|dynasty|regime|ruler|party|organi[sz]ation|group|province|region|city|governorate|subject|government|flag of|territory)", RegexOptions.IgnoreCase);

        /// <summary>A table of flags; false when it only holds other tables (a layout table).</summary>
        private bool Table(HNode t)
        {
            var rows = Rows(t).ToList();
            if (rows.Any(r => r.Descendants().Any(d => d.Tag == "table" && Images(d).Any()))) return false;
            // the grid, with cells that span rows / columns repeated
            var grid = new List<HNode?[]>();
            var spans = new Dictionary<int, (HNode Cell, int Left)>();
            foreach (var tr in rows)
            {
                var line = new List<HNode?>();
                var col = 0;
                foreach (var c in tr.Kids.Where(c => c.Tag is "th" or "td"))
                {
                    while (spans.TryGetValue(col, out var sp)) { line.Add(sp.Cell); if (sp.Left <= 1) spans.Remove(col); else spans[col] = (sp.Cell, sp.Left - 1); col++; }
                    int.TryParse(c.Attr("colspan"), out var cs); cs = Math.Clamp(cs, 1, 20);
                    int.TryParse(c.Attr("rowspan"), out var rs); rs = Math.Clamp(rs, 1, 200);
                    for (var i = 0; i < cs; i++)
                    {
                        line.Add(c);
                        if (rs > 1) spans[col] = (c, rs - 1);
                        col++;
                    }
                }
                while (spans.TryGetValue(col, out var sp2)) { line.Add(sp2.Cell); if (sp2.Left <= 1) spans.Remove(col); else spans[col] = (sp2.Cell, sp2.Left - 1); col++; }
                grid.Add(line.ToArray());
            }
            // header: the first row of th cells without pictures
            string[] names = [];
            var first = 0;
            for (var r = 0; r < Math.Min(2, grid.Count); r++)
            {
                var row = grid[r];
                if (row.Length >= 2 && row.All(c => c != null && c.Tag == "th") && !row.Any(c => Images(c!).Any(i => !IsFiav(i.File))))
                {
                    names = row.Select(c => c!.InnerText()).ToArray();
                    first = r + 1;
                    break;
                }
            }
            int Find(Regex rx) { for (var i = 0; i < names.Length; i++) if (rx.IsMatch(names[i])) return i; return -1; }
            int dateC = Find(DateCol), useC = Find(UseCol), descC = Find(DescCol), nameC = Find(NameCol);
            var flagC = Find(FlagCol);
            if (nameC == flagC) nameC = -1;
            for (var r = first; r < grid.Count; r++)
            {
                var row = grid[r];
                var picCells = row.Select((c, i) => (c, i)).Where(x => x.c != null && Images(x.c).Any(im => !IsFiav(im.File) && im.Width is 0 or >= 30)).Select(x => x.i).Distinct().ToList();
                if (picCells.Count == 0) continue;
                // a row of pictures with a row of captions under it
                var captionsBelow = names.Length == 0 && picCells.Count > 1 && r + 1 < grid.Count && !grid[r + 1].Any(c => c != null && Images(c).Any());
                var seen = new HashSet<HNode>();
                foreach (var ci in picCells)
                {
                    var cell = row[ci]!;
                    if (!seen.Add(cell)) continue;
                    string Cell(int i) => i >= 0 && i < row.Length && row[i] != null && row[i] != cell ? row[i]!.InnerText() : "";
                    string FirstLine(int i) => i >= 0 && i < row.Length && row[i] != null && row[i] != cell
                        ? (row[i]!.Lines().FirstOrDefault() ?? "").TrimStart('*', '•', ' ') : "";
                    var caption = captionsBelow ? (ci < grid[r + 1].Length ? grid[r + 1][ci]?.InnerText() ?? "" : "")
                        : string.Join(" ", new[] { cell.InnerText() }.Concat(row.Where(c => c != null && c != cell && !picCells.Contains(Array.IndexOf(row, c))).Distinct().Select(c => c!.InnerText())));
                    var fiav = useC >= 0 && useC < row.Length && row[useC] != null ? FiavOf(row[useC]!) : FiavOf(tr: row);
                    foreach (var i in Images(cell).Where(im => !IsFiav(im.File)))
                        Add(i.File, i.Thumb, i.Width, ItemFrom.Table, caption, Cell(dateC), FirstLine(useC), Cell(descC), Cell(nameC), fiav);
                }
            }
            return true;
        }

        private static string FiavOf(HNode?[] tr) => string.Join(" ", tr.Where(c => c != null).Distinct().Select(c => FiavOf(c!)).Where(s => s.Length > 0));
    }
}
