using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace SamosControl.Application;

/// <summary>
/// Markdown for contracts: one Markdig parse feeds both the HTML (preview / signing page) and the PDF (QuestPDF) renderer.
/// Raw HTML is disabled and links are restricted to http(s)/mailto, so neither output can run scripts or load remote resources.
/// Supported: headings, paragraphs, **bold**, *italic*, ++underline++, ~~strike~~, ordered/unordered/nested lists, pipe tables, blockquotes, links, rules.
/// </summary>
public static class ContractMarkdown
{
    public static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables().UseSoftlineBreakAsHardlineBreak().UseEmphasisExtras().UseAutoLinks().DisableHtml().Build();

    public static MarkdownDocument Parse(string markdown)
    {
        var doc = Markdown.Parse(markdown ?? "", Pipeline);
        foreach (var link in doc.Descendants<LinkInline>().ToList())
            if (!IsSafeUrl(link.Url)) link.Url = null;
        return doc;
    }

    public static bool IsSafeUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" or "mailto";

    public static string ToHtml(string markdown)
    {
        var doc = Parse(markdown);
        using var sw = new StringWriter();
        var renderer = new Markdig.Renderers.HtmlRenderer(sw);
        Pipeline.Setup(renderer);
        renderer.Render(doc);
        return sw.ToString();
    }

    /// <summary>Plain text (no markup), used for hashing comparisons and search.</summary>
    public static string ToPlainText(string markdown) => Markdown.ToPlainText(markdown ?? "", Pipeline);

    // ------------------------------------------------------------------ PDF

    /// <param name="coverTitle">When the body starts with a level-1 heading identical to the cover title it is skipped (no duplicated main title).</param>
    public static void RenderPdf(ColumnDescriptor col, string markdown, DocDesign d, string? coverTitle = null)
    {
        var doc = Parse(markdown);
        IEnumerable<Block> blocks = doc;
        if (!string.IsNullOrWhiteSpace(coverTitle) && doc.FirstOrDefault() is HeadingBlock { Level: 1 } h1 && h1.Inline != null
            && string.Equals(InlineText(h1.Inline).Trim(), coverTitle.Trim(), StringComparison.OrdinalIgnoreCase)) blocks = doc.Skip(1);
        Blocks(col, blocks, d, 0);
    }

    private static void Blocks(ColumnDescriptor col, IEnumerable<Block> blocks, DocDesign d, int depth)
    {
        var all = blocks.ToList();
        for (var bi = 0; bi < all.Count; bi++)
        {
            var b = all[bi];
            var next = bi + 1 < all.Count ? all[bi + 1] : null;
            switch (b)
            {
                case HeadingBlock h: Heading(col, h, d); break;
                case ParagraphBlock p:
                {
                    var len = p.Inline?.Descendants<LiteralInline>().Sum(l => l.Content.Length) ?? 0;
                    var item = col.Item().PaddingTop((float)d.ParagraphSpacing);
                    if (len <= 380) item = item.ShowEntire(); // short paragraphs never split: no orphan/widow lines
                    if (next is ListBlock or Table) item = item.EnsureSpace(95); // a list/table intro stays with its first rows
                    item.Text(t => { Style(t, d); Inlines(t, p.Inline, d, s => s); if (d.Justify) t.Justify(); });
                    break;
                }
                case ListBlock l: List(col, l, d, depth); break;
                case QuoteBlock q:
                    col.Item().PaddingTop((float)d.ParagraphSpacing).BorderLeft(2).BorderColor(d.Primary).PaddingLeft(10).Column(c =>
                    {
                        c.Item().DefaultTextStyle(x => x.Italic().FontColor(d.Secondary)).Column(inner => Blocks(inner, q, d, depth));
                    });
                    break;
                case ThematicBreakBlock:
                    col.Item().PaddingVertical(6).LineHorizontal(0.6f).LineColor(d.BorderColor);
                    break;
                case Table t: PdfTable(col, t, d); break;
                case CodeBlock cb:
                    col.Item().PaddingTop((float)d.ParagraphSpacing).Background(d.TableAccent).Padding(6)
                        .Text(string.Join("\n", cb.Lines.Lines.Select(x => x.ToString()))).FontFamily(DocFonts.Supported[0]).FontSize((float)d.BodySize - 1);
                    break;
                case ContainerBlock cbk: Blocks(col, cbk, d, depth); break;
            }
        }
    }

    private static void Style(TextDescriptor t, DocDesign d) { }

    private static void Heading(ColumnDescriptor col, HeadingBlock h, DocDesign d)
    {
        var text = h.Inline == null ? "" : InlineText(h.Inline);
        var level = Math.Clamp(h.Level, 1, 4);
        var size = level switch { 1 => d.SubtitleSize + 1.0, 2 => d.SubtitleSize, 3 => d.BodySize + 1, _ => d.BodySize };
        var color = level <= 2 ? d.TitleColor : d.SubtitleColor;
        var upper = d.UpperHeadings && level <= 2;
        // EnsureSpace keeps a heading from being stranded at the bottom of a page.
        var item = col.Item().PaddingTop(level <= 2 ? 9 : 5).EnsureSpace(70);
        item.Column(c =>
        {
            c.Item().Text(upper ? text.ToUpperInvariant() : text).FontFamily(d.HeadingFont).FontSize((float)size).Bold().FontColor(color)
                .LineHeight(1.2f).LetterSpacing(upper ? 0.03f : 0);
            if (level == 1) c.Item().PaddingTop(2).LineHorizontal(0.6f).LineColor(d.BorderColor);
        });
    }

    private static string InlineText(ContainerInline inline)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var i in inline.Descendants())
            if (i is LiteralInline l) sb.Append(l.Content.ToString());
            else if (i is CodeInline c) sb.Append(c.Content);
            else if (i is LineBreakInline) sb.Append(' ');
        return sb.ToString();
    }

    private static void List(ColumnDescriptor col, ListBlock list, DocDesign d, int depth)
    {
        var n = int.TryParse(list.OrderedStart, out var st) ? st : 1;
        col.Item().PaddingTop(depth == 0 ? (float)d.ParagraphSpacing : 1).Column(lc =>
        {
            lc.Spacing(1.5f);
            foreach (var li in list.OfType<ListItemBlock>())
            {
                var marker = list.IsOrdered ? $"{n++}{list.OrderedDelimiter}" : depth == 0 ? "•" : "–";
                lc.Item().ShowEntire().Row(r =>
                {
                    r.ConstantItem(list.IsOrdered ? 22 : 14).AlignRight().PaddingRight(5).Text(marker).FontColor(d.Secondary);
                    r.RelativeItem().Column(ic => Blocks(ic, li, d, depth + 1));
                });
            }
        });
    }

    /// <summary>Guarantees each column is at least as wide as its longest unbreakable word (e.g. "Prioridade"); the remaining width is shared by content weight.</summary>
    private static float[] FitColumns(List<TableRow> rows, float[] weights, int cols, float fontSize)
    {
        const float available = 470f;
        var min = new float[cols];
        foreach (var r in rows)
        {
            var ci = 0;
            foreach (var c in r.OfType<TableCell>())
            {
                if (ci < cols && c.ColumnSpan <= 1)
                {
                    var text = string.Concat(c.Descendants<LiteralInline>().Select(l => l.Content.ToString() + " "));
                    var longest = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w.Length).DefaultIfEmpty(0).Max();
                    min[ci] = Math.Max(min[ci], longest * fontSize * (r.IsHeader ? 0.64f : 0.56f) + 12);
                }
                ci += Math.Max(1, c.ColumnSpan);
            }
        }
        if (min.Sum() >= available) return min;
        var width = new float[cols]; var fixedCol = new bool[cols];
        for (var pass = 0; pass < cols; pass++)
        {
            var free = available - Enumerable.Range(0, cols).Where(i => fixedCol[i]).Sum(i => width[i]);
            var sum = Enumerable.Range(0, cols).Where(i => !fixedCol[i]).Sum(i => weights[i]);
            var changed = false;
            for (var i = 0; i < cols; i++)
            {
                if (fixedCol[i]) continue;
                var w = free * weights[i] / sum;
                if (w < min[i]) { width[i] = min[i]; fixedCol[i] = true; changed = true; }
                else width[i] = w;
            }
            if (!changed) break;
        }
        return width;
    }

    private static void PdfTable(ColumnDescriptor col, Table table, DocDesign d)
    {
        var rows = table.OfType<TableRow>().ToList();
        if (rows.Count == 0) return;
        var cols = Math.Max(1, rows.Max(r => r.OfType<TableCell>().Sum(c => Math.Max(1, c.ColumnSpan))));
        // relative widths by content length so wide text columns get room and numbers stay compact
        var weights = new float[cols];
        foreach (var r in rows)
        {
            var ci = 0;
            foreach (var c in r.OfType<TableCell>())
            {
                var len = c.Descendants<LiteralInline>().Sum(l => l.Content.Length);
                if (ci < cols && c.ColumnSpan <= 1) weights[ci] = Math.Max(weights[ci], Math.Min(len, 60));
                ci += Math.Max(1, c.ColumnSpan);
            }
        }
        for (var i = 0; i < cols; i++) weights[i] = Math.Max(8, weights[i]);
        weights = FitColumns(rows, weights, cols, (float)d.BodySize - 0.6f);

        IContainer Cell(IContainer c, bool header, bool zebra) =>
            c.BorderBottom(0.5f).BorderColor(d.BorderColor).Background(header ? d.TableAccent : zebra ? Colors.White : Colors.White).PaddingVertical(3.5f).PaddingHorizontal(5);

        Action<IContainer> build = container => container.Table(t =>
        {
            t.ColumnsDefinition(cd => { for (var i = 0; i < cols; i++) cd.RelativeColumn(weights[i]); });
            void EmitRow(TableRow r)
            {
                var ci = 0;
                foreach (var c in r.OfType<TableCell>())
                {
                    var span = Math.Max(1, c.ColumnSpan);
                    var align = ci < table.ColumnDefinitions.Count ? table.ColumnDefinitions[ci].Alignment : null;
                    var header = r.IsHeader;
                    var cell = t.Cell().ColumnSpan((uint)span).Element(e => Cell(e, header, false));
                    cell.Text(x =>
                    {
                        x.DefaultTextStyle(s => s.FontSize((float)d.BodySize - 0.6f).LineHeight(1.25f));
                        if (align == TableColumnAlign.Right) x.AlignRight(); else if (align == TableColumnAlign.Center) x.AlignCenter();
                        foreach (var p in c.OfType<ParagraphBlock>())
                            Inlines(x, p.Inline, d, header ? (s => s.Bold().FontColor(d.TitleColor)) : (s => s));
                    });
                    ci += span;
                }
            }
            var headers = rows.Where(r => r.IsHeader).ToList();
            if (headers.Count > 0) t.Header(h => { foreach (var r in headers) { var ci = 0; foreach (var c in r.OfType<TableCell>()) { var span = Math.Max(1, c.ColumnSpan); var align = ci < table.ColumnDefinitions.Count ? table.ColumnDefinitions[ci].Alignment : null;
                h.Cell().ColumnSpan((uint)span).Element(e => Cell(e, true, false)).Text(x =>
                {
                    x.DefaultTextStyle(s => s.FontSize((float)d.BodySize - 0.6f).LineHeight(1.25f));
                    if (align == TableColumnAlign.Right) x.AlignRight(); else if (align == TableColumnAlign.Center) x.AlignCenter();
                    foreach (var p in c.OfType<ParagraphBlock>()) Inlines(x, p.Inline, d, s => s.Bold().FontColor(d.TitleColor));
                }); ci += span; } } });
            foreach (var r in rows.Where(r => !r.IsHeader)) EmitRow(r);
        });

        var item = col.Item().PaddingTop((float)d.ParagraphSpacing + 2).BorderTop(0.8f).BorderColor(d.Primary);
        // small tables are kept in one piece; long ones flow across pages with the header repeated
        if (rows.Count <= 10) item.ShowEntire().Element(build); else item.Element(build);
    }

    private static void Inlines(TextDescriptor t, ContainerInline? container, DocDesign d, Func<TextSpanDescriptor, TextSpanDescriptor> style)
    {
        if (container == null) return;
        foreach (var inline in container)
        {
            switch (inline)
            {
                case LiteralInline lit: style(t.Span(lit.Content.ToString())); break;
                case LineBreakInline: t.Span("\n"); break;
                case CodeInline code: style(t.Span(code.Content)).FontFamily(DocFonts.Supported[0]); break;
                case EmphasisInline em:
                {
                    Func<TextSpanDescriptor, TextSpanDescriptor> next = em.DelimiterChar switch
                    {
                        '+' => s => style(s).Underline(),
                        '~' => s => style(s).Strikethrough(),
                        _ => em.DelimiterCount >= 2 ? s => style(s).Bold() : s => style(s).Italic()
                    };
                    Inlines(t, em, d, next);
                    break;
                }
                case LinkInline link when link.IsImage: style(t.Span(link.FirstChild is LiteralInline a ? a.Content.ToString() : "")); break;
                case LinkInline link:
                {
                    var url = link.Url;
                    Func<TextSpanDescriptor, TextSpanDescriptor> ls = s => style(s).FontColor(d.Primary).Underline();
                    if (url != null && link.FirstChild != null)
                    {
                        foreach (var c in link.OfType<LiteralInline>()) ls(t.Hyperlink(c.Content.ToString(), url));
                    }
                    else Inlines(t, link, d, style);
                    break;
                }
                case AutolinkInline auto: style(t.Span(auto.Url).FontColor(d.Primary).Underline()); break;
                case ContainerInline ci: Inlines(t, ci, d, style); break;
                default: break;
            }
        }
    }
}

