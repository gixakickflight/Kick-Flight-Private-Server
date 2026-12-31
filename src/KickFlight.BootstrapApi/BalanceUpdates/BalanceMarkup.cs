using System.Net;
using System.Text;

namespace KickFlight.BootstrapApi.BalanceUpdates;

/// <summary>
/// The Discord-like Markdown of balance posts, as HTML. Everything is encoded and only the tags written here can
/// appear. Both passes are hand-written, single-direction scans (no backtracking expressions), so hostile text
/// costs no more than linear time.
/// </summary>
/// <param name="iconSource">The img src for a name placeholder, or null to show the name alone.</param>
public sealed class BalanceMarkup(NameCatalog catalog, string language, Func<CatalogEntity, string?> iconSource)
{
    private const int MaxListDepth = 5;
    private const int MaxLabelLength = 300;
    private const int MaxUrlLength = 2048;
    private const int MaxValueLength = 24;

    /// <summary>A whole body. <c>#</c> becomes <c>h3</c>: the page and post titles are above it.</summary>
    public string Render(string text)
    {
        var output = new StringBuilder();
        Blocks(output, text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'), quotes: true);
        return output.ToString();
    }

    /// <summary>Formatting within a line, such as a title.</summary>
    public string Inline(string text, bool links = true)
    {
        var parts = new List<string>();
        var run = new StringBuilder();
        var open = new List<(string Mark, int Part)>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var noBacktick = false;

        void Flush()
        {
            if (run.Length == 0) return;
            parts.Add(Values(run.ToString()));
            run.Clear();
        }

        void Add(string html)
        {
            Flush();
            parts.Add(html);
        }

        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (c == '\\' && char.IsAscii(next) && (char.IsPunctuation(next) || char.IsSymbol(next)))
            {
                run.Append(next);
                i += 2;
            }
            else if (c == '\n')
            {
                Add("<br>");
                i++;
            }
            else if (c == '`' && !noBacktick && next != '`' && text.IndexOf('`', i + 1) is var tick && tick > i)
            {
                Add("<code>" + Encode(text[(i + 1)..tick]) + "</code>");
                i = tick + 1;
            }
            else if (c == '`')
            {
                if (next != '`' && text.IndexOf('`', i + 1) < 0) noBacktick = true;
                run.Append(c);
                i++;
            }
            else if (c == '{' && next == '{' && Placeholder(text, i, out var name, out var end))
            {
                Add(Chip(name));
                i = end;
            }
            else if (links && c == '[' && Link(text, i, out var anchor, out end))
            {
                Add(anchor);
                i = end;
            }
            else if (links && c == '<' && AngleLink(text, i, out anchor, out end))
            {
                Add(anchor);
                i = end;
            }
            else if (links && c == 'h' && (i == 0 || !char.IsAsciiLetterOrDigit(text[i - 1])) &&
                     string.CompareOrdinal(text, i, "https://", 0, 8) == 0)
            {
                var scanned = i;
                while (scanned < text.Length && !char.IsWhiteSpace(text[scanned]) && text[scanned] is not ('<' or '>')) scanned++;
                end = scanned;
                while (end > i && ".,;:!?)]}'\"*~。、）」".Contains(text[end - 1])) end--;
                var url = text[i..end];
                if (IsSafeUrl(url))
                {
                    Add(Anchor(url, Encode(url)));
                    i = end;
                }
                else
                {
                    run.Append(text, i, scanned - i);
                    i = scanned;
                }
            }
            else if (c is '*' or '_' or '~')
            {
                var length = 1;
                while (i + length < text.Length && text[i + length] == c) length++;
                Flush();
                Emphasis(c, length, i > 0 ? text[i - 1] : ' ', i + length < text.Length ? text[i + length] : ' ');
                i += length;
            }
            else
            {
                run.Append(c);
                i++;
            }
        }

        Flush();
        return string.Concat(parts);

        // Delimiters are written as text and turned into tags only once their pair shows up.
        void Emphasis(char mark, int length, char before, char after)
        {
            var canOpen = !char.IsWhiteSpace(after);
            var canClose = !char.IsWhiteSpace(before);
            if (mark == '_')
            {
                canOpen &= !char.IsLetterOrDigit(before);
                canClose &= !char.IsLetterOrDigit(after);
            }

            var one = mark.ToString();
            var two = one + one;
            string[] units;
            if (mark == '~')
            {
                units = length == 2 ? [two] : [];
            }
            else
            {
                var singleFirst = open.Count > 0 && open[^1].Mark == one;
                units = length switch
                {
                    1 => [one],
                    2 => [two],
                    3 => canClose && singleFirst ? [one, two] : [two, one],
                    _ => [],
                };
            }

            if (units.Length == 0) parts.Add(new string(mark, length));
            foreach (var unit in units)
            {
                if (canClose && counts.GetValueOrDefault(unit) > 0)
                {
                    var opener = open[^1];
                    while (true)
                    {
                        opener = open[^1];
                        open.RemoveAt(open.Count - 1);
                        counts[opener.Mark]--;
                        if (opener.Mark == unit) break;
                    }

                    var tag = unit switch { "**" => "strong", "__" => "u", "~~" => "del", _ => "em" };
                    parts[opener.Part] = "<" + tag + ">";
                    parts.Add("</" + tag + ">");
                }
                else
                {
                    if (canOpen)
                    {
                        open.Add((unit, parts.Count));
                        counts[unit] = counts.GetValueOrDefault(unit) + 1;
                    }

                    parts.Add(unit);
                }
            }
        }
    }

    private sealed class Item
    {
        public List<string> Lines { get; } = [];
        public List<Listing> Children { get; } = [];
    }

    private sealed record Listing(int Indent, string Tag, int Number)
    {
        public List<Item> Items { get; } = [];
    }

    private void Blocks(StringBuilder output, IReadOnlyList<string> lines, bool quotes)
    {
        var paragraph = new List<string>();
        var roots = new List<Listing>();
        var open = new List<Listing>();
        string? section = null;

        void CloseParagraph()
        {
            if (paragraph.Count == 0) return;
            output.Append("<p>").Append(Inline(string.Join('\n', paragraph))).Append("</p>");
            paragraph.Clear();
        }

        void CloseLists()
        {
            foreach (var list in roots) TopList(output, list, section);
            roots.Clear();
            open.Clear();
        }

        void CloseAll()
        {
            CloseParagraph();
            CloseLists();
        }

        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index].TrimEnd();
            if (line.Length == 0)
            {
                CloseAll();
                continue;
            }

            if (quotes && line.StartsWith(">>> ", StringComparison.Ordinal))
            {
                CloseAll();
                Quote(output, [line[4..], .. lines.Skip(index + 1)]);
                return;
            }

            if (quotes && IsQuote(line))
            {
                CloseAll();
                var quoted = new List<string>();
                for (; index < lines.Count && IsQuote(lines[index].TrimEnd()); index++)
                {
                    quoted.Add(lines[index].Length > 2 ? lines[index][2..] : "");
                }

                index--;
                Quote(output, quoted);
                continue;
            }

            var hashes = 0;
            while (hashes < line.Length && line[hashes] == '#') hashes++;
            if (hashes is >= 1 and <= 3 && hashes < line.Length && line[hashes] == ' ')
            {
                CloseAll();
                var heading = line[hashes..].Trim();
                section = BalanceMarkdown.SectionOf(heading);
                output.Append("<h").Append(hashes + 2);
                if (section is not null) output.Append(" class=\"sec ").Append(section).Append('"');
                output.Append('>').Append(Inline(heading)).Append("</h").Append(hashes + 2).Append('>');
                continue;
            }

            if (ListItem(line, out var indent, out var tag, out var number, out var item))
            {
                CloseParagraph();
                while (open.Count > 0 && indent < open[^1].Indent) open.RemoveAt(open.Count - 1);
                var deeper = open.Count == 0 || (indent > open[^1].Indent && open.Count < MaxListDepth);
                if (!deeper && open[^1].Tag != tag)
                {
                    open.RemoveAt(open.Count - 1);
                    deeper = true;
                }

                if (deeper)
                {
                    var list = new Listing(indent, tag, number);
                    (open.Count == 0 ? roots : open[^1].Items[^1].Children).Add(list);
                    open.Add(list);
                }

                var added = new Item();
                added.Lines.Add(item);
                open[^1].Items.Add(added);
                continue;
            }

            // An indented line continues the list item above it.
            if (open.Count > 0 && line[0] is ' ' or '\t')
            {
                open[^1].Items[^1].Lines.Add(line.TrimStart());
                continue;
            }

            CloseLists();
            paragraph.Add(line);
        }

        CloseAll();
    }

    /// <summary>Bullets that start with a disc or kicker become cards; the others stay an ordinary list.</summary>
    private void TopList(StringBuilder output, Listing list, string? section)
    {
        if (list.Tag != "ul")
        {
            PlainList(output, list);
            return;
        }

        string? current = null;
        foreach (var item in list.Items)
        {
            var entity = CardOf(item.Lines[0], out var rest);
            var wanted = entity is null ? "<ul>" : section is null ? "<ul class=\"cards\">" : $"<ul class=\"cards {section}\">";
            if (wanted != current)
            {
                if (current is not null) output.Append("</ul>");
                output.Append(wanted);
                current = wanted;
            }

            if (entity is null) PlainItem(output, item);
            else Card(output, entity, rest, item);
        }

        output.Append("</ul>");
    }

    private void PlainList(StringBuilder output, Listing list)
    {
        output.Append('<').Append(list.Tag);
        if (list.Tag == "ol" && list.Number != 1) output.Append(" start=\"").Append(list.Number).Append('"');
        output.Append('>');
        foreach (var item in list.Items) PlainItem(output, item);
        output.Append("</").Append(list.Tag).Append('>');
    }

    private void PlainItem(StringBuilder output, Item item)
    {
        output.Append("<li>").Append(string.Join("<br>", item.Lines.Select(line => Inline(line))));
        foreach (var child in item.Children) PlainList(output, child);
        output.Append("</li>");
    }

    /// <summary>
    /// The entity a bullet is about: it starts with <c>{{ Name }}</c>, possibly in bold. <paramref name="rest"/> is
    /// what follows the name and its colon or dash.
    /// </summary>
    private CatalogEntity? CardOf(string line, out string rest)
    {
        rest = "";
        var bold = line.StartsWith("**{{", StringComparison.Ordinal);
        var start = bold ? 2 : 0;
        if (string.CompareOrdinal(line, start, "{{", 0, 2) != 0 || !Placeholder(line, start, out var name, out var end)) return null;
        if (catalog.Find(name) is not { } entity) return null;

        var after = line[end..];
        if (bold)
        {
            if (after.StartsWith("**", StringComparison.Ordinal)) after = after[2..];
            else if (after.StartsWith(":**", StringComparison.Ordinal)) after = after[3..];
            else return null;
        }

        after = after.TrimStart();
        if (after.Length > 0 && after[0] is ':' or '：' or '-' or '–' or '—') rest = after[1..].Trim();
        // "{{ A }} and {{ B }}: ..." is about both, so it stays a sentence.
        else if (after.Contains("{{", StringComparison.Ordinal)) return null;
        else rest = after;
        return entity;
    }

    private void Card(StringBuilder output, CatalogEntity entity, string rest, Item item)
    {
        var kind = entity.Kind == EntityKind.Disc ? "disc" : "kicker";
        output.Append("<li class=\"item ").Append(kind).Append("\"><div class=\"head\">");
        if (iconSource(entity) is { } icon)
        {
            output.Append("<span class=\"art\"><img class=\"").Append(kind).Append("\" src=\"").Append(Encode(icon))
                .Append("\" alt=\"\"></span>");
        }

        output.Append("<strong class=\"name\">").Append(Encode(entity.NameIn(language))).Append("</strong></div>");

        var rows = new StringBuilder();
        if (rest.Length > 0) Rows(rows, rest, []);
        foreach (var line in item.Lines.Skip(1)) Rows(rows, line, []);
        foreach (var child in item.Children.SelectMany(list => list.Items))
        {
            for (var i = 0; i < child.Lines.Count; i++)
            {
                Rows(rows, child.Lines[i], i == child.Lines.Count - 1 ? child.Children : []);
            }
        }

        if (rows.Length > 0) output.Append("<ul class=\"rows\">").Append(rows).Append("</ul>");
        output.Append("</li>");
    }

    /// <summary>One row per change. A line is only split where each piece is evidently a change of its own.</summary>
    private void Rows(StringBuilder output, string text, IReadOnlyList<Listing> children)
    {
        string[] pieces = [text];
        // Formatting or a link may span a semicolon.
        if (text.IndexOfAny(['*', '~', '`', '[', '_']) < 0)
        {
            var split = text.Split(new[] { ';', '；' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (split.Length > 1 && split.All(piece => piece.Contains('→') || BalanceMarkdown.IsEffectAdjusted(piece)))
            {
                pieces = split;
            }
        }

        for (var i = 0; i < pieces.Length; i++)
        {
            output.Append("<li>").Append(Row(pieces[i]));
            if (i == pieces.Length - 1)
            {
                foreach (var child in children) PlainList(output, child);
            }

            output.Append("</li>");
        }
    }

    /// <summary>"label old → new" laid out in columns; anything else is written as it is.</summary>
    private string Row(string text)
    {
        var arrow = text.IndexOf('→');
        if (arrow < 0 || text.IndexOf('→', arrow + 1) >= 0) return Inline(text);

        var oldEnd = arrow;
        while (oldEnd > 0 && text[oldEnd - 1] == ' ') oldEnd--;
        var oldStart = oldEnd;
        while (oldStart > 0 && oldEnd - oldStart < MaxValueLength && IsValue(text[oldStart - 1])) oldStart--;
        var newStart = arrow + 1;
        while (newStart < text.Length && text[newStart] == ' ') newStart++;
        var newEnd = newStart;
        while (newEnd < text.Length && newEnd - newStart < MaxValueLength && IsValue(text[newEnd])) newEnd++;
        while (newEnd > newStart && text[newEnd - 1] is '.' or ',') newEnd--;

        var before = text[oldStart..oldEnd];
        var after = text[newStart..newEnd];
        var label = text[..oldStart].TrimEnd().TrimEnd(':', '：').TrimEnd();
        // Words around an arrow, or formatting that the cut would break, are left as written.
        if (!before.Any(char.IsAsciiDigit) || !after.Any(char.IsAsciiDigit) || label.IndexOfAny(['*', '~', '`', '[', '_']) >= 0)
        {
            return Inline(text);
        }

        var output = new StringBuilder("<span class=\"kv\">");
        if (label.Length > 0) output.Append("<span class=\"label\">").Append(Inline(label)).Append("</span> ");
        output.Append("<span class=\"chg\"><span class=\"old\">").Append(Encode(before))
            .Append("</span> <span class=\"arr\">→</span> <b class=\"new\">").Append(Encode(after)).Append("</b></span>");
        var tail = text[newEnd..].Trim();
        if (tail.Length > 0 && tail != ".") output.Append(" <span class=\"tail\">").Append(Inline(tail)).Append("</span>");
        return output.Append("</span>").ToString();
    }

    private void Quote(StringBuilder output, IReadOnlyList<string> lines)
    {
        output.Append("<blockquote>");
        Blocks(output, lines, quotes: false);
        output.Append("</blockquote>");
    }

    private static bool IsQuote(string line) => line == ">" || line.StartsWith("> ", StringComparison.Ordinal);

    private static bool ListItem(string line, out int indent, out string tag, out int number, out string item)
    {
        var start = 0;
        indent = 0;
        for (; start < line.Length && line[start] is ' ' or '\t'; start++) indent += line[start] == '\t' ? 2 : 1;
        tag = "ul";
        number = 1;
        item = "";

        var end = start;
        if (end < line.Length && line[end] is '-' or '*' or '+')
        {
            end++;
        }
        else
        {
            while (end < line.Length && end - start < 9 && char.IsAsciiDigit(line[end])) end++;
            if (end == start || end >= line.Length || line[end] is not ('.' or ')')) return false;
            tag = "ol";
            number = int.Parse(line.AsSpan(start, end - start));
            end++;
        }

        if (end >= line.Length || line[end] != ' ') return false;
        item = line[end..].Trim();
        return item.Length > 0;
    }

    private static bool Placeholder(string text, int start, out string name, out int end)
    {
        var close = start + 2;
        while (close < text.Length && text[close] is not ('{' or '}')) close++;
        var found = close + 1 < text.Length && text[close] == '}' && text[close + 1] == '}';
        name = found ? text[(start + 2)..close].Trim() : "";
        end = close + 2;
        return found && name.Length > 0;
    }

    /// <summary>An icon chip for a known name, and the plain name otherwise.</summary>
    private string Chip(string name)
    {
        var entity = catalog.Find(name);
        if (entity is null) return Encode(name);

        var icon = iconSource(entity);
        var image = icon is null
            ? ""
            : $"<img class=\"{(entity.Kind == EntityKind.Disc ? "disc" : "kicker")}\" src=\"{Encode(icon)}\" alt=\"\">";
        return $"<span class=\"chip\">{image}<span>{Encode(entity.NameIn(language))}</span></span>";
    }

    private bool Link(string text, int start, out string html, out int end)
    {
        html = "";
        end = 0;
        var close = start + 1;
        // Brackets inside a label are not supported, which also keeps every scan short.
        while (close < text.Length && close - start <= MaxLabelLength && text[close] is not ('[' or ']' or '\n')) close++;
        if (close + 1 >= text.Length || text[close] != ']' || text[close + 1] != '(') return false;

        var depth = 0;
        var stop = close + 2;
        for (; stop < text.Length && stop - close <= MaxUrlLength + 3 && !char.IsWhiteSpace(text[stop]); stop++)
        {
            if (text[stop] == '(') depth++;
            else if (text[stop] == ')' && depth-- == 0) break;
        }

        if (stop >= text.Length || text[stop] != ')') return false;
        var url = text[(close + 2)..stop];
        if (url.Length > 2 && url[0] == '<' && url[^1] == '>') url = url[1..^1];
        if (close == start + 1 || !IsSafeUrl(url)) return false;

        html = Anchor(url, Inline(text[(start + 1)..close], links: false));
        end = stop + 1;
        return true;
    }

    private static bool AngleLink(string text, int start, out string html, out int end)
    {
        html = "";
        end = 0;
        if (string.CompareOrdinal(text, start + 1, "https://", 0, 8) != 0) return false;
        var close = start + 1;
        while (close < text.Length && close - start <= MaxUrlLength + 1 && text[close] != '>' && text[close] != '<' &&
               !char.IsWhiteSpace(text[close])) close++;
        if (close >= text.Length || text[close] != '>') return false;
        var url = text[(start + 1)..close];
        if (!IsSafeUrl(url)) return false;
        html = Anchor(url, Encode(url));
        end = close + 1;
        return true;
    }

    private static bool IsSafeUrl(string url) =>
        url.Length <= MaxUrlLength && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
        !url.Any(char.IsControl) && Uri.TryCreate(url, UriKind.Absolute, out var parsed) &&
        parsed.Scheme == Uri.UriSchemeHttps && parsed.Host.Length > 0 && parsed.UserInfo.Length == 0;

    private static string Anchor(string url, string label) =>
        $"<a href=\"{Encode(url)}\" rel=\"noopener noreferrer\">{label}</a>";

    /// <summary>Encodes a run of text, making "before → after" values stand out.</summary>
    private static string Values(string text)
    {
        if (!text.Contains('→')) return Encode(text);

        var output = new StringBuilder();
        var done = 0;
        for (var arrow = text.IndexOf('→'); arrow >= 0; arrow = text.IndexOf('→', arrow + 1))
        {
            var oldEnd = arrow;
            while (oldEnd > done && arrow - oldEnd < 4 && text[oldEnd - 1] == ' ') oldEnd--;
            var oldStart = oldEnd;
            while (oldStart > done && oldEnd - oldStart < MaxValueLength && IsValue(text[oldStart - 1])) oldStart--;
            var newStart = arrow + 1;
            while (newStart < text.Length && newStart - arrow <= 4 && text[newStart] == ' ') newStart++;
            var newEnd = newStart;
            while (newEnd < text.Length && newEnd - newStart < MaxValueLength && IsValue(text[newEnd])) newEnd++;
            while (newEnd > newStart && text[newEnd - 1] is '.' or ',') newEnd--;

            if (oldStart == oldEnd || newStart == newEnd)
            {
                output.Append(Encode(text[done..arrow])).Append("<span class=\"arr\">→</span>");
                done = arrow + 1;
                continue;
            }

            output.Append(Encode(text[done..oldStart]))
                .Append("<span class=\"chg\"><span class=\"old\">").Append(Encode(text[oldStart..oldEnd]))
                .Append("</span> <span class=\"arr\">→</span> <b class=\"new\">").Append(Encode(text[newStart..newEnd]))
                .Append("</b></span>");
            done = newEnd;
        }

        return output.Append(Encode(text[done..])).ToString();
    }

    private static bool IsValue(char c) => char.IsAsciiLetterOrDigit(c) || c is '.' or ',' or '%' or '+' or '-' or '×' or '/' or '秒';

    private static string Encode(string text) => WebUtility.HtmlEncode(text);
}
