// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace NSail.Text;

/// <summary>Renders a closed subset of markdown — headings (1-6), blockquote, ordered and
/// unordered lists nested to any depth, paragraphs, inline bold/italic and a link — to HTML or
/// to text, plus the images, pipe tables and inline code spans a MarkdownOptions admits. Nothing
/// else: code fences and everything an option did not open are not recognized and pass through
/// as literal text. Source text is HTML-encoded before any tag is added, so the input never
/// needs to be trusted, and a link or an image whose scheme is not one of the few allowed stays
/// literal text.</summary>
public static class Markdown
{
    static readonly Regex Heading = new(@"^(#{1,6})\s+(.*)$", RegexOptions.Compiled);
    // The header-attribute form Pandoc, PHP Markdown Extra and kramdown share: a trailing
    // "{#id}" names the heading, so one section keeps one id in every language it is written in.
    static readonly Regex ExplicitId = new(@"\s*\{#([\p{L}\p{N}_-]+)\}\s*$", RegexOptions.Compiled);
    static readonly Regex OrderedItem = new(@"^\d+\.\s+(.*)$", RegexOptions.Compiled);
    static readonly Regex UnorderedItem = new(@"^[-*]\s+(.*)$", RegexOptions.Compiled);
    // Both emphases in one pattern, and matched in one pass: two passes let the shorter one
    // read the delimiters the longer one just wrote, so bold rendered as "*loud*" comes back
    // out as italic.
    static readonly Regex Emphasis = new(@"\*\*(.+?)\*\*|\*(.+?)\*", RegexOptions.Compiled);
    static readonly Regex Link = new(@"\[([^\]]+)\]\(([^)\s]+)\)", RegexOptions.Compiled);
    static readonly Regex Image = new(@"!\[([^\]]*)\]\(([^)\s]+)\)", RegexOptions.Compiled);
    // A row of at least two cells, and a rule whose cells are dashes with an optional
    // alignment colon at either end — the two lines together are what makes a table, so a
    // paragraph that happens to start with a pipe is still a paragraph.
    static readonly Regex TableRow = new(@"^\s*\|(.+)\|\s*$", RegexOptions.Compiled);
    static readonly Regex TableRule = new(@"^\s*\|(\s*:?-{1,}:?\s*\|)+\s*$", RegexOptions.Compiled);

    const char Hold = '\u0001';
    const char Release = '\u0002';
    static readonly Regex Placeholder = new("\u0001(\\d+)\u0002", RegexOptions.Compiled);

    static readonly string[] ImageSchemes = ["http://", "https://"];

    public static string ToHtml(string? markdown)
    {
        return ToHtml(markdown, null);
    }

    public static string ToHtml(string? markdown, MarkdownOptions? options)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return string.Empty;
        }

        options ??= MarkdownOptions.Prose;

        var html = new StringBuilder();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var block in Read(markdown, options))
        {
            AppendHtml(html, block, options, seen);
        }

        return html.ToString();
    }

    /// <summary>The document's headings in the order they appear, each with the id the rendered
    /// heading carries — what an index is built from, so the rail and the anchors it points at
    /// cannot drift.</summary>
    public static IReadOnlyList<MarkdownHeading> Headings(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return [];
        }

        var headings = new List<MarkdownHeading>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var block in Read(markdown, MarkdownOptions.Prose))
        {
            if (block.Kind != MarkdownBlockKind.Heading)
            {
                continue;
            }

            var text = Inline(block.Lines[0], html: false, MarkdownStyle.Plain, MarkdownOptions.Prose);

            headings.Add(new MarkdownHeading(block.Level, text, Unique(block.Id ?? Slug(block.Lines[0]), seen)));
        }

        return headings;
    }

    // A repeated heading takes "-1", "-2"… after its slug, in document order, so every id is
    // unique and Headings and the rendered anchors derive the same one.
    static string Unique(string slug, HashSet<string> seen)
    {
        if (slug.Length == 0)
        {
            return slug;
        }

        var candidate = slug;
        var suffix = 0;

        while (!seen.Add(candidate))
        {
            suffix++;
            candidate = $"{slug}-{suffix.ToString(CultureInfo.InvariantCulture)}";
        }

        return candidate;
    }

    /// <summary>The id a heading of this text wears: its words with the markup spent, accents
    /// stripped, lowercased, and every run of anything else a single hyphen.</summary>
    public static string Slug(string? heading)
    {
        if (string.IsNullOrWhiteSpace(heading))
        {
            return string.Empty;
        }

        var text = Inline(heading, html: false, MarkdownStyle.Plain, MarkdownOptions.Prose)
            .Normalize(NormalizationForm.FormD);

        var slug = new StringBuilder(text.Length);

        foreach (var character in text)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(character))
            {
                slug.Append(char.ToLowerInvariant(character));
            }
            else if (slug.Length > 0 && slug[^1] != '-')
            {
                slug.Append('-');
            }
        }

        return slug.ToString().Trim('-');
    }

    /// <summary>The same source with the markup spent rather than dropped: emphasis becomes
    /// whatever the style's delimiters are, a bullet its marker, and a link its text. A null
    /// style reads as MarkdownStyle.Plain, which keeps nothing but the words.</summary>
    public static string ToText(string? markdown, MarkdownStyle? style = null)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return string.Empty;
        }

        style ??= MarkdownStyle.Plain;

        var text = new StringBuilder();

        // Prose whichever options a page renders the same source with: an image and a table
        // that a wire cannot draw stay the characters their author typed.
        foreach (var block in Read(markdown, MarkdownOptions.Prose))
        {
            AppendText(text, block, style);
        }

        return text.ToString().TrimEnd('\n');
    }

    static void AppendHtml(StringBuilder html, MarkdownBlock block, MarkdownOptions options, HashSet<string> seen)
    {
        switch (block.Kind)
        {
            case MarkdownBlockKind.Heading:
                var anchor = options.Anchors
                    ? string.Create(CultureInfo.InvariantCulture, $" id=\"{Unique(block.Id ?? Slug(block.Lines[0]), seen)}\"")
                    : string.Empty;

                html.Append(CultureInfo.InvariantCulture, $"<h{block.Level}{anchor}>{Inline(block.Lines[0], html: true, MarkdownStyle.Plain, options)}</h{block.Level}>");
                break;

            case MarkdownBlockKind.Quote:
                html.Append("<blockquote>");

                foreach (var paragraph in block.Lines)
                {
                    html.Append(CultureInfo.InvariantCulture, $"<p>{Inline(paragraph, html: true, MarkdownStyle.Plain, options)}</p>");
                }

                html.Append("</blockquote>");
                break;

            case MarkdownBlockKind.OrderedList:
            case MarkdownBlockKind.UnorderedList:
                AppendList(html, block, options, seen);
                break;

            case MarkdownBlockKind.Table:
                AppendTable(html, block, options);
                break;

            default:
                html.Append(CultureInfo.InvariantCulture, $"<p>{Inline(block.Lines[0], html: true, MarkdownStyle.Plain, options)}</p>");
                break;
        }
    }

    // An item's text stands bare in its <li>, as a tight list draws it; an item whose text a
    // blank line split, and every item of a list whose items a blank line parts, wears a <p> per
    // part, as CommonMark draws a loose list.
    static void AppendList(StringBuilder html, MarkdownBlock list, MarkdownOptions options, HashSet<string> seen)
    {
        var tag = list.Kind == MarkdownBlockKind.OrderedList ? "ol" : "ul";

        html.Append(CultureInfo.InvariantCulture, $"<{tag}>");

        foreach (var item in list.Items)
        {
            html.Append("<li>");

            foreach (var part in item.Parts)
            {
                if (part.Kind != MarkdownBlockKind.Paragraph)
                {
                    AppendHtml(html, part, options, seen);
                    continue;
                }

                var text = Inline(part.Lines[0], html: true, MarkdownStyle.Plain, options);

                html.Append(item.Loose || list.Loose ? $"<p>{text}</p>" : text);
            }

            html.Append("</li>");
        }

        html.Append(CultureInfo.InvariantCulture, $"</{tag}>");
    }

    static void AppendTable(StringBuilder html, MarkdownBlock block, MarkdownOptions options)
    {
        html.Append("<table><thead><tr>");

        foreach (var cell in Cells(block.Lines[0]))
        {
            html.Append(CultureInfo.InvariantCulture, $"<th>{Inline(cell, html: true, MarkdownStyle.Plain, options)}</th>");
        }

        html.Append("</tr></thead><tbody>");

        foreach (var row in block.Lines.Skip(1))
        {
            html.Append("<tr>");

            foreach (var cell in Cells(row))
            {
                html.Append(CultureInfo.InvariantCulture, $"<td>{Inline(cell, html: true, MarkdownStyle.Plain, options)}</td>");
            }

            html.Append("</tr>");
        }

        html.Append("</tbody></table>");
    }

    static void AppendText(StringBuilder text, MarkdownBlock block, MarkdownStyle style)
    {
        switch (block.Kind)
        {
            case MarkdownBlockKind.Quote:
                foreach (var paragraph in block.Lines)
                {
                    text.Append(style.Quote).Append(Inline(paragraph, html: false, style, MarkdownOptions.Prose)).Append('\n');
                }

                break;

            case MarkdownBlockKind.OrderedList:
            case MarkdownBlockKind.UnorderedList:
                AppendItems(text, block, style, 0);
                break;

            default:
                text.Append(Inline(block.Lines[0], html: false, style, MarkdownOptions.Prose)).Append('\n');
                break;
        }

        text.Append('\n');
    }

    // One line per item, under its parent and two spaces deeper per level, each list counting
    // from one, and a blank line between the items of a loose list; an item's text that follows
    // its nested list, each paragraph of a quote in it and each row of a table in it, takes a
    // line of its own at the nested items' depth.
    static void AppendItems(StringBuilder text, MarkdownBlock list, MarkdownStyle style, int depth)
    {
        var indent = new string(' ', depth * 2);
        var number = 1;

        foreach (var item in list.Items)
        {
            if (list.Loose && number > 1)
            {
                text.Append('\n');
            }

            var marker = list.Kind == MarkdownBlockKind.OrderedList
                ? number.ToString(CultureInfo.InvariantCulture) + ". "
                : style.Bullet;

            for (var index = 0; index < item.Parts.Count; index++)
            {
                var part = item.Parts[index];

                if (part.Kind == MarkdownBlockKind.Quote)
                {
                    foreach (var paragraph in part.Lines)
                    {
                        text.Append(indent).Append("  ").Append(style.Quote)
                            .Append(Inline(paragraph, html: false, style, MarkdownOptions.Prose))
                            .Append('\n');
                    }

                    continue;
                }

                if (part.Kind == MarkdownBlockKind.Table)
                {
                    foreach (var row in part.Lines)
                    {
                        text.Append(indent).Append("  ").Append(row.TrimStart(' ', '\t')).Append('\n');
                    }

                    continue;
                }

                if (part.Kind != MarkdownBlockKind.Paragraph)
                {
                    AppendItems(text, part, style, depth + 1);
                    continue;
                }

                text.Append(indent)
                    .Append(index == 0 ? marker : "  ")
                    .Append(Inline(part.Lines[0], html: false, style, MarkdownOptions.Prose))
                    .Append('\n');
            }

            number++;
        }
    }

    static List<MarkdownBlock> Read(string markdown, MarkdownOptions options)
    {
        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var blocks = new List<MarkdownBlock>();
        var index = 0;

        while (index < lines.Length)
        {
            var line = lines[index];

            if (string.IsNullOrWhiteSpace(line))
            {
                index++;
                continue;
            }

            var heading = Heading.Match(line);

            if (heading.Success)
            {
                var title = heading.Groups[2].Value;
                var explicitId = ExplicitId.Match(title);

                if (explicitId.Success)
                {
                    title = title[..explicitId.Index];
                }

                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Heading, [title], heading.Groups[1].Value.Length, explicitId.Success ? explicitId.Groups[1].Value : null));
                index++;
                continue;
            }

            if (IsQuote(line))
            {
                var quoted = new List<string>();

                while (index < lines.Length && IsQuote(lines[index]))
                {
                    quoted.Add(StripQuoteMarker(lines[index]));
                    index++;
                }

                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Quote, JoinParagraphs(quoted)));
                continue;
            }

            if (OrderedItem.IsMatch(line) || UnorderedItem.IsMatch(line))
            {
                blocks.Add(ReadList(lines, ref index, options));
                continue;
            }

            if (IsTableHead(lines, index, options))
            {
                blocks.Add(new MarkdownBlock(MarkdownBlockKind.Table, ReadTable(lines, ref index)));
                continue;
            }

            var paragraph = new List<string>();

            while (index < lines.Length && IsParagraphLine(lines[index]) && !IsTableHead(lines, index, options))
            {
                paragraph.Add(lines[index]);
                index++;
            }

            blocks.Add(new MarkdownBlock(MarkdownBlockKind.Paragraph, [string.Join(' ', paragraph)]));
        }

        return blocks;
    }

    // The rule line is what declares a table, so the head is only a head with one under it —
    // and a caller that admits no tables never asks, which leaves both lines paragraph text.
    static bool IsTableHead(string[] lines, int index, MarkdownOptions options)
    {
        return options.Tables
            && index + 1 < lines.Length
            && TableRow.IsMatch(lines[index])
            && TableRule.IsMatch(lines[index + 1]);
    }

    static List<string> ReadTable(string[] lines, ref int index)
    {
        var rows = new List<string> { lines[index] };

        index += 2;

        while (index < lines.Length && TableRow.IsMatch(lines[index]))
        {
            rows.Add(lines[index]);
            index++;
        }

        return rows;
    }

    static IEnumerable<string> Cells(string row)
    {
        return TableRow.Match(row).Groups[1].Value.Split('|').Select(cell => cell.Trim());
    }

    static bool IsParagraphLine(string line)
    {
        return !string.IsNullOrWhiteSpace(line)
            && !Heading.IsMatch(line)
            && !IsQuote(line)
            && !OrderedItem.IsMatch(line)
            && !UnorderedItem.IsMatch(line);
    }

    // CommonMark's list item: a line indented to at least an item's content column — where the
    // text after its marker starts — belongs to that item, a marker there opening a list nested
    // in it, a quote or a table there a block of its own inside it, and any other text continuing
    // its own. A blank line ends the list unless the next line is indented into it or is a
    // sibling at the margin, and a sibling after a blank makes its list loose. What stands at the
    // margin is a sibling only with the top list's marker kind, and anything indented short of
    // the content column ends the list, as a lazy continuation is not read.
    static MarkdownBlock ReadList(string[] lines, ref int index, MarkdownOptions options)
    {
        var open = new List<OpenList>();
        var separated = false;

        while (index < lines.Length)
        {
            var line = lines[index];

            if (string.IsNullOrWhiteSpace(line))
            {
                var next = index + 1;

                while (next < lines.Length && string.IsNullOrWhiteSpace(lines[next]))
                {
                    next++;
                }

                if (next == lines.Length || (Indent(lines[next]) < open[0].Content && !IsSibling(lines[next], open[0].Block.Kind)))
                {
                    break;
                }

                index = next;
                separated = true;
                continue;
            }

            var indent = Indent(line);
            var text = line.TrimStart(' ', '\t');
            var owner = open.FindLastIndex(level => level.Content <= indent);
            var marker = OrderedItem.Match(text);
            var kind = MarkdownBlockKind.OrderedList;

            if (!marker.Success)
            {
                marker = UnorderedItem.Match(text);
                kind = MarkdownBlockKind.UnorderedList;
            }

            if (!marker.Success)
            {
                if (owner < 0)
                {
                    break;
                }

                open.RemoveRange(owner + 1, open.Count - owner - 1);

                var item = open[owner].Block.Items[^1];
                var content = open[owner].Content;
                var last = item.Parts[^1];

                if (IsQuote(text))
                {
                    var quoted = new List<string>();

                    while (index < lines.Length && IsQuote(lines[index]) && Indent(lines[index]) >= content)
                    {
                        quoted.Add(StripQuoteMarker(lines[index]));
                        index++;
                    }

                    item.Parts.Add(new MarkdownBlock(MarkdownBlockKind.Quote, JoinParagraphs(quoted)));
                    item.Loose |= separated;
                    separated = false;
                    continue;
                }

                if (IsTableHead(lines, index, options) && Indent(lines[index + 1]) >= content)
                {
                    var rows = new List<string> { lines[index] };

                    index += 2;

                    while (index < lines.Length && TableRow.IsMatch(lines[index]) && Indent(lines[index]) >= content)
                    {
                        rows.Add(lines[index]);
                        index++;
                    }

                    item.Parts.Add(new MarkdownBlock(MarkdownBlockKind.Table, rows));
                    item.Loose |= separated;
                    separated = false;
                    continue;
                }

                if (!separated && last.Kind == MarkdownBlockKind.Paragraph)
                {
                    item.Parts[^1] = Paragraph($"{last.Lines[0]} {text}");
                }
                else
                {
                    item.Parts.Add(Paragraph(text));
                    item.Loose |= separated;
                }
            }
            else if (owner < 0)
            {
                if (open.Count > 0 && (indent > 0 || open[0].Block.Kind != kind))
                {
                    break;
                }

                if (open.Count == 0)
                {
                    open.Add(new OpenList(new MarkdownBlock(kind, [])));
                }

                open.RemoveRange(1, open.Count - 1);
                open[0].Block.Loose |= separated;
                AddItem(open[0], marker, indent);
            }
            else
            {
                var sibling = owner + 1 < open.Count && open[owner + 1].Block.Kind == kind;

                open.RemoveRange(owner + (sibling ? 2 : 1), open.Count - owner - (sibling ? 2 : 1));

                if (!sibling)
                {
                    var nested = new OpenList(new MarkdownBlock(kind, []));

                    open[owner].Block.Items[^1].Parts.Add(nested.Block);
                    open.Add(nested);
                }
                else
                {
                    open[^1].Block.Loose |= separated;
                }

                AddItem(open[^1], marker, indent);
            }

            separated = false;
            index++;
        }

        return open[0].Block;
    }

    static bool IsSibling(string line, MarkdownBlockKind kind)
    {
        return kind == MarkdownBlockKind.OrderedList ? OrderedItem.IsMatch(line) : UnorderedItem.IsMatch(line);
    }

    static void AddItem(OpenList list, Match marker, int indent)
    {
        list.Block.Items.Add(new MarkdownItem([Paragraph(marker.Groups[1].Value)]));
        list.Content = indent + marker.Groups[1].Index;
    }

    static MarkdownBlock Paragraph(string text)
    {
        return new MarkdownBlock(MarkdownBlockKind.Paragraph, [text]);
    }

    // A tab advances to the next multiple of four, as CommonMark counts it.
    static int Indent(string line)
    {
        var column = 0;

        foreach (var character in line)
        {
            if (character == ' ')
            {
                column++;
            }
            else if (character == '\t')
            {
                column += 4 - (column % 4);
            }
            else
            {
                break;
            }
        }

        return column;
    }

    static List<string> JoinParagraphs(List<string> lines)
    {
        var paragraphs = new List<string>();
        var current = new List<string>();

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                Flush(paragraphs, current);
            }
            else
            {
                current.Add(line);
            }
        }

        Flush(paragraphs, current);

        return paragraphs;
    }

    static void Flush(List<string> paragraphs, List<string> current)
    {
        if (current.Count == 0)
        {
            return;
        }

        paragraphs.Add(string.Join(' ', current));
        current.Clear();
    }

    static bool IsQuote(string line)
    {
        return line.TrimStart().StartsWith('>');
    }

    static string StripQuoteMarker(string line)
    {
        var trimmed = line.TrimStart()[1..];

        return trimmed.StartsWith(' ') ? trimmed[1..] : trimmed;
    }

    static string Inline(string text, bool html, MarkdownStyle style, MarkdownOptions options)
    {
        var rendered = html ? WebUtility.HtmlEncode(text) : text;

        // Anchors and pictures are set aside as placeholders while the emphasis pass runs, so
        // a "*" in an address is never read as a delimiter; only an anchor's own text is
        // emphasized. Images before links, and only where they are admitted: "![alt](src)"
        // carries a link's own shape inside it, so the link pass would otherwise eat all but
        // the bang — which is exactly what a caller that admits no images still gets.
        var held = new List<string>();

        if (rendered.AsSpan().IndexOfAny(Hold, Release) >= 0)
        {
            rendered = rendered.Replace(Hold.ToString(), string.Empty, StringComparison.Ordinal)
                .Replace(Release.ToString(), string.Empty, StringComparison.Ordinal);
        }

        // A code span first: what it holds is its author's literal text, never markup.
        if (options.CodeSpans)
        {
            rendered = CodeSpans(rendered, held, html);
        }

        if (options.Images)
        {
            rendered = Image.Replace(rendered, match => Set(held, RenderImage(match, html, options)));
        }

        rendered = Link.Replace(rendered, match => Set(held, RenderLink(match, html, style, options)));
        rendered = Emphasis.Replace(rendered, match => RenderEmphasis(match, html, style));

        // A link's text may itself hold a picture's placeholder, so release until none is left.
        while (held.Count > 0 && Placeholder.IsMatch(rendered))
        {
            rendered = Placeholder.Replace(rendered, match => held[int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)]);
        }

        return rendered;
    }

    // CommonMark's code span: a run of backticks closes on the next run of exactly its length,
    // and one space is stripped from each end when both ends carry one and the content is not
    // all spaces. A run with no partner on the line stays the literal backticks it is.
    static string CodeSpans(string text, List<string> held, bool html)
    {
        if (!text.Contains('`', StringComparison.Ordinal))
        {
            return text;
        }

        var result = new StringBuilder(text.Length);
        var index = 0;

        while (index < text.Length)
        {
            if (text[index] != '`')
            {
                result.Append(text[index]);
                index++;
                continue;
            }

            var length = RunLength(text, index);
            var contentStart = index + length;
            var close = contentStart;

            while (close < text.Length)
            {
                if (text[close] != '`')
                {
                    close++;
                    continue;
                }

                var run = RunLength(text, close);

                if (run == length)
                {
                    break;
                }

                close += run;
            }

            if (close >= text.Length)
            {
                result.Append(text, index, length);
                index = contentStart;
                continue;
            }

            var content = text[contentStart..close];

            if (content.Length >= 2 && content[0] == ' ' && content[^1] == ' ' && content.AsSpan().ContainsAnyExcept(' '))
            {
                content = content[1..^1];
            }

            result.Append(Set(held, html ? $"<code>{content}</code>" : content));
            index = close + length;
        }

        return result.ToString();
    }

    static int RunLength(string text, int start)
    {
        var end = start;

        while (end < text.Length && text[end] == '`')
        {
            end++;
        }

        return end - start;
    }

    static string Set(List<string> held, string rendered)
    {
        held.Add(rendered);

        return $"{Hold}{held.Count - 1}{Release}";
    }

    static string RenderImage(Match match, bool html, MarkdownOptions options)
    {
        var alt = match.Groups[1].Value;
        var address = match.Groups[2].Value;

        if (!IsDrawable(address))
        {
            return match.Value;
        }

        if (!html)
        {
            return alt;
        }

        return $"<img src=\"{Resolve(address, options.BasePath)}\" alt=\"{alt}\" loading=\"lazy\" />";
    }

    // A relative address is a file the document's own folder carries; anything with a scheme
    // has to be one of the two that can only fetch a picture — "javascript:" is the reason this
    // renderer never trusts its input, and a data URI is a payload rather than an address.
    static bool IsDrawable(string address)
    {
        return !address.Contains(':', StringComparison.Ordinal)
            || ImageSchemes.Any(scheme => address.StartsWith(scheme, StringComparison.OrdinalIgnoreCase));
    }

    static string Resolve(string address, string? basePath)
    {
        if (string.IsNullOrEmpty(basePath) || address.Contains(':', StringComparison.Ordinal) || address.StartsWith('/'))
        {
            return address;
        }

        return basePath.EndsWith('/') ? basePath + address : $"{basePath}/{address}";
    }

    static string RenderEmphasis(Match match, bool html, MarkdownStyle style)
    {
        if (match.Groups[1].Success)
        {
            return html
                ? $"<strong>{match.Groups[1].Value}</strong>"
                : style.Bold + match.Groups[1].Value + style.Bold;
        }

        return html
            ? $"<em>{match.Groups[2].Value}</em>"
            : style.Italic + match.Groups[2].Value + style.Italic;
    }

    static string RenderLink(Match match, bool html, MarkdownStyle style, MarkdownOptions options)
    {
        var text = Emphasis.Replace(match.Groups[1].Value, inner => RenderEmphasis(inner, html, style));
        var address = match.Groups[2].Value;

        // An address this renderer may not draw as a door stays the literal text it was written
        // as: a "javascript:" href is the whole reason it never trusts its input. WebAddress
        // holds that rule, for every surface that draws an address nobody derived. What a
        // document rendered inside the app admits on top of it is a bare fragment — a section
        // of the chapter already open, which names no host to decide about.
        var fragment = options.AppLinks && address.StartsWith('#');

        if (!fragment && !WebAddress.IsNavigable(address, withinApp: options.AppLinks))
        {
            return match.Value;
        }

        if (html)
        {
            return $"<a href=\"{address}\" rel=\"noopener noreferrer\">{text}</a>";
        }

        return style.ShowsLinkAddress ? $"{text} ({address})" : text;
    }

    enum MarkdownBlockKind
    {
        Paragraph,
        Heading,
        Quote,
        OrderedList,
        UnorderedList,
        Table,
    }

    sealed record MarkdownBlock(MarkdownBlockKind Kind, IReadOnlyList<string> Lines, int Level = 0, string? Id = null)
    {
        public List<MarkdownItem> Items { get; } = [];

        public bool Loose { get; set; }
    }

    // The blocks an item holds in order: paragraphs of its text and the lists, quotes and tables
    // nested in it.
    sealed class MarkdownItem(List<MarkdownBlock> parts)
    {
        public List<MarkdownBlock> Parts { get; } = parts;

        public bool Loose { get; set; }
    }

    // The list a line may still join, and the content column of its newest item.
    sealed class OpenList(MarkdownBlock block)
    {
        public MarkdownBlock Block { get; } = block;

        public int Content { get; set; }
    }
}
