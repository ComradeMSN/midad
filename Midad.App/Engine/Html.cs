using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Midad.Engine;

/// <summary>
/// A small HTML tree for reading Wikipedia pages (MediaWiki writes balanced, well-formed HTML, so a tag stack is enough).
/// </summary>
public sealed class HNode
{
    public string Tag { get; }
    public HNode? Parent { get; private set; }
    public List<HNode> Kids { get; } = new();
    /// <summary>The text of a text node (decoded); null for elements.</summary>
    public string? Text { get; }
    private readonly Dictionary<string, string>? _attrs;

    private HNode(string tag, Dictionary<string, string>? attrs, string? text) { Tag = tag; _attrs = attrs; Text = text; }

    public string Attr(string name) => _attrs != null && _attrs.TryGetValue(name, out var v) ? v : "";
    public bool HasClass(string c) => _attrs != null && _attrs.TryGetValue("class", out var v) && (" " + v + " ").Contains(" " + c + " ");
    public bool IsText => Text != null;

    public IEnumerable<HNode> Descendants()
    {
        var stack = new Stack<HNode>();
        for (var i = Kids.Count - 1; i >= 0; i--) stack.Push(Kids[i]);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            yield return n;
            for (var i = n.Kids.Count - 1; i >= 0; i--) stack.Push(n.Kids[i]);
        }
    }

    public IEnumerable<HNode> Elements(string tag) => Descendants().Where(n => n.Tag == tag);

    /// <summary>The words inside, with spaces where blocks and cells meet; references ([1]) and hidden parts left out.</summary>
    public string InnerText()
    {
        var sb = new StringBuilder();
        Write(this, sb, false);
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

    /// <summary>The words inside, one line per line break, paragraph or list item.</summary>
    public string[] Lines()
    {
        var sb = new StringBuilder();
        Write(this, sb, true);
        return sb.ToString().Split('\n').Select(l => Regex.Replace(l, @"\s+", " ").Trim()).Where(l => l.Length > 0).ToArray();
    }

    private static readonly HashSet<string> Breaks = ["br", "p", "div", "li", "td", "th", "tr", "dd", "dt", "figcaption", "h2", "h3", "h4", "h5", "table"];
    private static readonly HashSet<string> LineBreaks = ["br", "p", "div", "li", "dd", "dt", "ul", "ol"];

    private static void Write(HNode n, StringBuilder sb, bool lines)
    {
        if (n.Text != null) { sb.Append(n.Text); return; }
        // footnote marks, hidden sort keys, styles
        if (n.Tag is "style" or "script") return;
        if (n.HasClass("reference") || n.HasClass("noprint") || n.HasClass("sortkey") || n.HasClass("mw-editsection") || n.Attr("style").Contains("display:none")) return;
        var brk = lines && LineBreaks.Contains(n.Tag) ? '\n' : Breaks.Contains(n.Tag) ? ' ' : '\0';
        if (brk != '\0') sb.Append(brk);
        foreach (var k in n.Kids) Write(k, sb, lines);
        if (brk != '\0') sb.Append(brk);
    }

    private static readonly HashSet<string> Void = ["img", "br", "hr", "link", "meta", "input", "wbr", "source", "col", "area", "base", "embed", "param", "track"];
    private static readonly Regex Token = new(@"<!--.*?-->|<(?<close>/)?(?<tag>[a-zA-Z][a-zA-Z0-9]*)(?<attrs>(?:[^>""']|""[^""]*""|'[^']*')*)>|(?<text>[^<]+|<)", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex AttrRx = new(@"(?<n>[a-zA-Z_:][-a-zA-Z0-9_:.]*)(?:\s*=\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)'|(?<v>[^\s>]+)))?", RegexOptions.Compiled);

    /// <summary>Builds the tree; a closing tag with no open match is ignored, one that skips open tags closes them too.</summary>
    public static HNode Parse(string html)
    {
        var root = new HNode("#root", null, null);
        var cur = root;
        foreach (Match m in Token.Matches(html))
        {
            if (m.Groups["text"].Success)
            {
                cur.Kids.Add(new HNode("#text", null, WebUtility.HtmlDecode(m.Groups["text"].Value)) { Parent = cur });
                continue;
            }
            if (!m.Groups["tag"].Success) continue; // a comment
            var tag = m.Groups["tag"].Value.ToLowerInvariant();
            if (m.Groups["close"].Success)
            {
                for (var n = cur; n != root; n = n.Parent!)
                    if (n.Tag == tag) { cur = n.Parent!; break; }
                continue;
            }
            Dictionary<string, string>? attrs = null;
            var raw = m.Groups["attrs"].Value;
            if (raw.Length > 0)
            {
                attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (Match a in AttrRx.Matches(raw)) attrs[a.Groups["n"].Value] = WebUtility.HtmlDecode(a.Groups["v"].Value);
            }
            var node = new HNode(tag, attrs, null) { Parent = cur };
            cur.Kids.Add(node);
            if (!Void.Contains(tag) && !raw.TrimEnd().EndsWith('/')) cur = node;
        }
        return root;
    }
}
