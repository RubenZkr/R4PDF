using PdfSharpCore.Drawing;
using R4PDF.Models;
using R4PDF.Models.Elements;
using R4PDF.Parsing;

namespace R4PDF.Rendering;

public class TableRenderer
{
    public sealed class SplitRenderResult
    {
        public double HeightUsed { get; init; }
        public TableElement? RenderedPart { get; init; }
        public TableElement? Remainder { get; init; }
    }

    private const double DefaultCellPadding = PdfDefaults.TableCellPadding;

    /// <summary>Room between the text of a badge cell and the edge of its label.</summary>
    private const double BadgePaddingX = 4;

    private const double BadgePaddingY = 1.5;

    /// <summary>Records the anchors and links of the rows; set during the final render pass only.</summary>
    internal LayoutRecorder? Recorder { get; set; }

    public double Render(XGraphics gfx, TableElement table, ResolvedStyle style, double x, double y,
        double availableWidth)
    {
        var result = RenderWithContinuation(gfx, table, style, x, y, availableWidth, double.MaxValue, true);
        return result.HeightUsed;
    }

    /// <summary>
    ///     The height of the whole table and of its start (the header and the first row), without drawing
    ///     it; used to keep a heading together with the table that follows it.
    /// </summary>
    public (double Full, double Start) Measure(XGraphics gfx, TableElement table, ResolvedStyle style,
        double availableWidth)
    {
        if (table.Columns.Count == 0)
            return (0, 0);

        var columnWidths = CalculateColumnWidths(table, availableWidth);
        var headerHeight = table.ShowHeader ? MeasureHeaderHeight(gfx, table, columnWidths) : 0;
        var full = headerHeight + MeasureRowsHeight(gfx, table, columnWidths, 0, table.Rows.Count, style);
        var start = headerHeight + (table.Rows.Count > 0 ? MeasureDataRowHeight(gfx, table, table.Rows[0], columnWidths, style) : 0);
        return (full, start);
    }

    /// <summary>
    ///     The height of the start of the table (the header and the first row), without measuring the
    ///     rest; see <see cref="Measure" />.
    /// </summary>
    public double MeasureStart(XGraphics gfx, TableElement table, ResolvedStyle style, double availableWidth)
    {
        if (table.Columns.Count == 0)
            return 0;

        var columnWidths = CalculateColumnWidths(table, availableWidth);
        var headerHeight = table.ShowHeader ? MeasureHeaderHeight(gfx, table, columnWidths) : 0;
        return headerHeight + (table.Rows.Count > 0 ? MeasureDataRowHeight(gfx, table, table.Rows[0], columnWidths, style) : 0);
    }

    public SplitRenderResult RenderWithContinuation(XGraphics gfx, TableElement table, ResolvedStyle style,
        double x, double y, double availableWidth, double availableHeight, bool allowSplit)
    {
        if (table.Columns.Count == 0)
            return new SplitRenderResult { HeightUsed = 0, RenderedPart = (TableElement)table.Clone(), Remainder = null };

        var columnWidths = CalculateColumnWidths(table, availableWidth);
        var currentY = y;
        var borderPen = ResolveBorderPen(table.Borders, table.NoBorders);
        var heightUsed = 0d;
        var renderedCount = table.Rows.Count;

        var headerHeight = table.ShowHeader ? MeasureHeaderHeight(gfx, table, columnWidths) : 0;
        if (table.ShowHeader && headerHeight > availableHeight)
            return new SplitRenderResult { HeightUsed = 0, RenderedPart = null, Remainder = (TableElement)table.Clone() };

        if (!allowSplit)
        {
            var fullHeight = headerHeight + MeasureRowsHeight(gfx, table, columnWidths, 0, table.Rows.Count, style);
            if (fullHeight > availableHeight)
                return new SplitRenderResult { HeightUsed = 0, RenderedPart = null, Remainder = (TableElement)table.Clone() };
        }

        if (table.ShowHeader)
        {
            currentY += RenderHeaderRow(gfx, table, columnWidths, x, currentY, borderPen);
            heightUsed += headerHeight;
        }

        for (var i = 0; i < table.Rows.Count; i++)
        {
            var row = table.Rows[i];
            var layout = LayoutRow(gfx, table, row, columnWidths, style);
            var rowHeight = layout.RowHeight;
            var remainingHeight = availableHeight - heightUsed;

            if (rowHeight > remainingHeight)
            {
                renderedCount = i;
                break;
            }

            XBrush? rowBackground = null;
            if (row.BackgroundColor != null)
                rowBackground = new XSolidBrush(ColorParser.Parse(row.BackgroundColor));
            else if (table.AlternateRowColors && i % 2 == 1)
                rowBackground =
                    new XSolidBrush(ColorParser.Parse(table.AlternateColor, XColor.FromArgb(245, 245, 245)));

            Recorder?.Record(row.Anchor, row.Link, new XRect(x, currentY, columnWidths.Sum(), rowHeight));
            currentY += RenderDataRow(gfx, table, row, layout, columnWidths, x, currentY, borderPen, rowBackground);
            heightUsed += rowHeight;
        }

        // The parts share their rows with this table: rendering never changes a row, so moving them is
        // enough, and copying every remaining row on every page made long tables quadratic.
        var renderedPart = renderedCount > 0 || table.ShowHeader
            ? table.CloneWithRows(table.Rows.GetRange(0, renderedCount))
            : null;

        var remainder = renderedCount < table.Rows.Count
            ? table.CloneWithRows(table.Rows.GetRange(renderedCount, table.Rows.Count - renderedCount))
            : null;

        return new SplitRenderResult
        {
            HeightUsed = heightUsed,
            RenderedPart = renderedPart,
            Remainder = remainder
        };
    }

    private double[] CalculateColumnWidths(TableElement table, double availableWidth)
    {
        var widths = new double[table.Columns.Count];
        double totalFixed = 0;
        var autoCount = 0;

        for (var i = 0; i < table.Columns.Count; i++)
        {
            var colWidth = table.Columns[i].Width;
            if (colWidth != null && colWidth.EndsWith('%'))
            {
                var pct = double.Parse(colWidth.TrimEnd('%')) / 100.0;
                widths[i] = availableWidth * pct;
                totalFixed += widths[i];
            }
            else if (colWidth != null)
            {
                widths[i] = UnitConverter.ToPoints(colWidth);
                totalFixed += widths[i];
            }
            else
            {
                autoCount++;
            }
        }

        if (autoCount > 0)
        {
            var remaining = Math.Max(0, availableWidth - totalFixed) / autoCount;
            for (var i = 0; i < widths.Length; i++)
                if (widths[i] == 0)
                    widths[i] = remaining;
        }

        return widths;
    }

    private double MeasureHeaderHeight(XGraphics gfx, TableElement table, double[] columnWidths)
    {
        var headerFont = HeaderFont(table);
        var lineHeight = headerFont.Height;
        var maxLines = 1;
        for (var i = 0; i < table.Columns.Count; i++)
        {
            var cellWidth = columnWidths[i] - DefaultCellPadding * 2;
            var wrapped = WrapCell(gfx, table.Columns[i].Name, headerFont, cellWidth);
            if (wrapped.Count > maxLines)
                maxLines = wrapped.Count;
        }

        return lineHeight * maxLines + DefaultCellPadding * 2;
    }

    private XFont HeaderFont(TableElement table)
    {
        if (table.HeaderStyle == null)
            return GetFont(FontFamilies.Helvetica, PdfDefaults.TableHeaderFontSize, XFontStyle.Bold);

        var fontFamily = table.HeaderStyle.FontFamily ?? FontFamilies.Helvetica;
        var fontSize = table.HeaderStyle.FontSize ?? PdfDefaults.TableHeaderFontSize;
        var fontStyle = XFontStyle.Regular;
        if (table.HeaderStyle.FontWeight?.Equals(FontWeights.Bold, StringComparison.OrdinalIgnoreCase) == true)
            fontStyle |= XFontStyle.Bold;

        return GetFont(fontFamily, fontSize, fontStyle);
    }

    private double MeasureRowsHeight(XGraphics gfx, TableElement table, double[] columnWidths, int start, int count,
        ResolvedStyle style)
    {
        var total = 0d;
        for (var i = start; i < start + count; i++)
            total += MeasureDataRowHeight(gfx, table, table.Rows[i], columnWidths, style);
        return total;
    }

    private double MeasureDataRowHeight(XGraphics gfx, TableElement table, TableRow row, double[] columnWidths,
        ResolvedStyle? style = null)
    {
        return LayoutRow(gfx, table, row, columnWidths, style).RowHeight;
    }

    /// <summary>The cells of a row laid out over their lines; measuring and drawing a row share it.</summary>
    private sealed record RowLayout(List<CellLayout> Cells, double CellPadding, double ContentHeight)
    {
        public double RowHeight => ContentHeight + CellPadding * 2;
    }

    private RowLayout LayoutRow(XGraphics gfx, TableElement table, TableRow row, double[] columnWidths,
        ResolvedStyle? style)
    {
        var cellPadding = GetDataCellPadding(table);
        var cellCount = Math.Min(row.Cells.Count, table.Columns.Count);
        var cells = new List<CellLayout>(cellCount);
        var contentHeight = (double)CellFont(table, row, null, style).Height;

        for (var i = 0; i < cellCount; i++)
        {
            var cell = LayoutCell(gfx, table, row, i, columnWidths[i], cellPadding, style);
            cells.Add(cell);
            contentHeight = Math.Max(contentHeight, cell.Height);
        }

        return new RowLayout(cells, cellPadding, contentHeight);
    }

    private double RenderHeaderRow(XGraphics gfx, TableElement table, double[] columnWidths, double x, double y,
        XPen? borderPen)
    {
        var headerFont = HeaderFont(table);
        var headerBrush = XBrushes.White;
        var headerBgColor = XColors.DarkGray;

        if (table.HeaderStyle != null)
        {
            headerBrush = new XSolidBrush(ColorParser.Parse(table.HeaderStyle.Color, XColors.White));
            headerBgColor = ColorParser.Parse(table.HeaderStyle.BackgroundColor, XColors.DarkGray);
        }

        var lineHeight = headerFont.Height;

        var wrappedHeaders = new List<string>[table.Columns.Count];
        var maxLines = 1;
        for (var i = 0; i < table.Columns.Count; i++)
        {
            var cellWidth = columnWidths[i] - DefaultCellPadding * 2;
            wrappedHeaders[i] = WrapCell(gfx, table.Columns[i].Name, headerFont, cellWidth);
            if (wrappedHeaders[i].Count > maxLines)
                maxLines = wrappedHeaders[i].Count;
        }

        var rowHeight = lineHeight * maxLines + DefaultCellPadding * 2;
        var currentX = x;

        gfx.DrawRectangle(new XSolidBrush(headerBgColor), x, y, columnWidths.Sum(), rowHeight);

        for (var i = 0; i < table.Columns.Count; i++)
        {
            var format = GetCellFormat(table.Columns[i].Alignment);
            var lines = wrappedHeaders[i];

            for (var li = 0; li < lines.Count; li++)
            {
                var lineRect = new XRect(currentX + DefaultCellPadding, y + DefaultCellPadding + li * lineHeight,
                    columnWidths[i] - DefaultCellPadding * 2, lineHeight);
                gfx.DrawString(lines[li], headerFont, headerBrush, lineRect, format);
            }

            if (borderPen != null)
                gfx.DrawRectangle(borderPen, currentX, y, columnWidths[i], rowHeight);

            currentX += columnWidths[i];
        }

        return rowHeight;
    }

    private double RenderDataRow(XGraphics gfx, TableElement table, TableRow row, RowLayout layout,
        double[] columnWidths, double x, double y, XPen? borderPen, XBrush? rowBackground)
    {
        var cellPadding = layout.CellPadding;
        var cells = layout.Cells;
        var cellCount = cells.Count;
        var contentHeight = layout.ContentHeight;
        var rowHeight = layout.RowHeight;
        var middle = string.Equals(table.VerticalAlignment, "middle", StringComparison.OrdinalIgnoreCase);
        var currentX = x;

        if (rowBackground != null)
            gfx.DrawRectangle(rowBackground, x, y, columnWidths.Sum(), rowHeight);

        for (var i = 0; i < cellCount; i++)
        {
            var cell = cells[i];
            var cellStyle = CellStyleAt(row, i);
            var alignment = i < table.Columns.Count ? table.Columns[i].Alignment : null;
            var format = GetCellFormat(alignment);
            var top = y + cellPadding + (middle ? (contentHeight - cell.Height) / 2 : 0);
            var indent = Indent(cellStyle);
            var inset = BadgeInset(cellStyle) + indent;

            if (cellStyle?.BackgroundColor != null)
            {
                var background = new XSolidBrush(ColorParser.Parse(cellStyle.BackgroundColor));
                if (cellStyle.Badge)
                    DrawBadge(gfx, background, cellStyle.DotColor, cell, format, currentX + cellPadding + indent, top,
                        columnWidths[i] - cellPadding * 2 - indent);
                else
                    gfx.DrawRectangle(background, currentX, y, columnWidths[i], rowHeight);
            }

            var lineTop = top;
            var lastLineEnd = currentX + cellPadding + inset;
            for (var li = 0; li < cell.Lines.Count; li++)
            {
                var line = cell.Lines[li];
                var lineHeight = cell.LineHeights[li];
                var left = currentX + cellPadding + inset;

                if (cell.IsRuns)
                {
                    var lineWidth = line.Sum(segment => segment.Width);
                    var lineX = format.Alignment switch
                    {
                        XStringAlignment.Center => left + (cell.TextWidth - lineWidth) / 2,
                        XStringAlignment.Far => left + cell.TextWidth - lineWidth,
                        _ => left
                    };
                    var baseline = lineTop + line.Max(segment => Ascent(segment.Font));
                    foreach (var segment in line)
                    {
                        if (segment.Background != null)
                        {
                            var chipHeight = segment.Font.GetHeight() + ChipPaddingY * 2;
                            var chipTop = lineTop + (lineHeight - chipHeight) / 2;
                            gfx.DrawRoundedRectangle(segment.Background, lineX, chipTop, segment.Width, chipHeight,
                                chipHeight * 0.6, chipHeight * 0.6);
                            gfx.DrawString(segment.Text, segment.Font, segment.Brush, lineX + ChipPaddingX, baseline,
                                BaselineFormat);
                            if (segment.Run is { } chipRun)
                                Recorder?.Record(chipRun.Anchor, chipRun.Link, new XRect(lineX, lineTop, segment.Width, lineHeight));
                            lineX += segment.Width;
                            continue;
                        }

                        gfx.DrawString(segment.Text, segment.Font, segment.Brush, lineX, baseline, BaselineFormat);
                        if (segment.Run is { } run)
                            Recorder?.Record(run.Anchor, run.Link, new XRect(lineX, lineTop, segment.Width, lineHeight));
                        lineX += segment.Width;
                    }

                    lastLineEnd = lineX;
                }
                else
                {
                    var segment = line[0];
                    gfx.DrawString(segment.Text, segment.Font, segment.Brush,
                        new XRect(left, lineTop, cell.TextWidth, lineHeight), format);
                    if (cellStyle?.Leader == true)
                        lastLineEnd = left + TextMeasure.Width(gfx, segment.Text, segment.Font);
                }

                if (li == cell.Lines.Count - 1 && cellStyle?.Leader == true)
                    DrawLeader(gfx, cellStyle.LeaderColor, lastLineEnd, currentX + columnWidths[i] - cellPadding,
                        lineTop + Ascent(line[0].Font));

                lineTop += lineHeight;
            }

            if (cellStyle?.BorderBottomColor != null)
            {
                var width = UnitConverter.ToPoints(cellStyle.BorderBottomWidth, 0.75);
                gfx.DrawLine(new XPen(ColorParser.Parse(cellStyle.BorderBottomColor), width),
                    currentX, y + rowHeight - width / 2, currentX + columnWidths[i], y + rowHeight - width / 2);
            }

            if (borderPen != null)
                gfx.DrawRectangle(borderPen, currentX, y, columnWidths[i], rowHeight);

            currentX += columnWidths[i];
        }

        return rowHeight;
    }

    private static readonly XStringFormat BaselineFormat = new()
    {
        Alignment = XStringAlignment.Near,
        LineAlignment = XLineAlignment.BaseLine
    };

    private const double DotSize = 5;
    private const double DotGap = 4;
    private const double LeaderGap = 6;

    /// <summary>
    ///     A rounded label as wide as the longest line plus its padding (and dot), placed like the text
    ///     (left, centred or right) within the content area of the cell.
    /// </summary>
    private static void DrawBadge(XGraphics gfx, XBrush brush, string? dotColor, CellLayout cell,
        XStringFormat format, double left, double top, double width)
    {
        var lineWidths = cell.Lines.Select(line => line.Sum(segment => segment.Text.Length == 0
            ? 0
            : TextMeasure.Width(gfx, segment.Text, segment.Font))).ToList();
        if (lineWidths.All(lineWidth => lineWidth == 0))
            return;

        var dot = dotColor != null ? DotSize + DotGap : 0;
        var badgeWidth = Math.Min(width, lineWidths.Max() + dot + BadgePaddingX * 2);
        var badgeHeight = cell.Height + BadgePaddingY * 2;
        var badgeX = format.Alignment switch
        {
            XStringAlignment.Center => left + (width - badgeWidth) / 2,
            XStringAlignment.Far => left + width - badgeWidth,
            _ => left
        };

        var corner = Math.Min(badgeHeight, cell.LineHeights[0] + BadgePaddingY * 2);
        gfx.DrawRoundedRectangle(brush, badgeX, top - BadgePaddingY, badgeWidth, badgeHeight, corner, corner);

        if (dotColor != null)
            gfx.DrawEllipse(new XSolidBrush(ColorParser.Parse(dotColor)), badgeX + BadgePaddingX,
                top + (cell.LineHeights[0] - DotSize) / 2, DotSize, DotSize);
    }

    /// <summary>A dotted line from the end of the text to the right edge of the cell, on the baseline.</summary>
    private static void DrawLeader(XGraphics gfx, string? color, double from, double to, double baseline)
    {
        from += LeaderGap;
        to -= LeaderGap;
        if (to - from < LeaderGap)
            return;

        var pen = new XPen(ColorParser.Parse(color, XColor.FromArgb(0xB9, 0xC0, 0xCD)), 1) { DashStyle = XDashStyle.Dot };
        gfx.DrawLine(pen, from, baseline, to, baseline);
    }

    /// <summary>
    ///     A run with a background as a single chip: the spaces before it as a gap, then the chip, on the
    ///     next line when it does not fit.
    /// </summary>
    private static void AddChip(XGraphics gfx, TextRun run, XFont font, XBrush brush, double maxWidth,
        List<List<Segment>> lines, ref double lineWidth)
    {
        var text = run.Text ?? string.Empty;
        var label = text.TrimStart();
        var gap = lines[^1].Count == 0 ? string.Empty : text[..(text.Length - label.Length)];
        var gapWidth = gap.Length == 0 ? 0 : TextMeasure.Width(gfx, gap, font);
        var width = TextMeasure.Width(gfx, label, font) + ChipPaddingX * 2;

        if (lineWidth + gapWidth + width > maxWidth && lines[^1].Count > 0)
        {
            lines.Add(new List<Segment>());
            lineWidth = 0;
            gap = string.Empty;
            gapWidth = 0;
        }

        if (gapWidth > 0)
            lines[^1].Add(new Segment(gap, font, brush, gapWidth));

        lines[^1].Add(new Segment(label, font, brush, width, run, new XSolidBrush(ColorParser.Parse(run.BackgroundColor))));
        lineWidth += gapWidth + width;
    }

    private static double Ascent(XFont font) => font.GetHeight() * font.CellAscent / font.CellSpace;

    /// <summary>A piece of a line of a cell, with its font, color and width.</summary>
    private sealed record Segment(string Text, XFont Font, XBrush Brush, double Width, TextRun? Run = null,
        XBrush? Background = null);

    /// <summary>Room between the text of a chip and the edge of its label.</summary>
    private const double ChipPaddingX = 3;

    private const double ChipPaddingY = 1;

    /// <summary>The lines of a cell and their heights; a line of a plain cell is a single segment.</summary>
    private sealed record CellLayout(List<List<Segment>> Lines, List<double> LineHeights, double TextWidth, bool IsRuns)
    {
        public double Height => LineHeights.Sum();
    }

    private CellLayout LayoutCell(XGraphics gfx, TableElement table, TableRow row, int index, double columnWidth,
        double cellPadding, ResolvedStyle? style)
    {
        var cellStyle = CellStyleAt(row, index);
        var font = CellFont(table, row, cellStyle, style);
        var brush = GetBrush(cellStyle?.TextColor ?? row.TextColor);
        var textWidth = TextWidth(columnWidth, cellPadding, cellStyle);

        if (cellStyle?.Runs is { Count: > 0 } runs)
        {
            var lines = WrapRuns(gfx, runs, table, row, cellStyle, style, brush, textWidth);
            return new CellLayout(lines, lines.Select(line => line.Count == 0 ? (double)font.Height : line.Max(segment => (double)segment.Font.Height)).ToList(), textWidth, true);
        }

        var plain = WrapCell(gfx, row.Cells[index], font, textWidth)
            .Select(line => new List<Segment> { new(line, font, brush, 0) })
            .ToList();
        return new CellLayout(plain, plain.Select(_ => (double)font.Height).ToList(), textWidth, false);
    }

    /// <summary>
    ///     The runs of a cell over lines: word by word, each word with the style of its run, a new line
    ///     where a run has a newline or the next word does not fit.
    /// </summary>
    private List<List<Segment>> WrapRuns(XGraphics gfx, IEnumerable<TextRun> runs, TableElement table,
        TableRow row, TableCellStyle cellStyle, ResolvedStyle? style, XBrush cellBrush, double maxWidth)
    {
        var lines = new List<List<Segment>> { new() };
        var lineWidth = 0d;

        foreach (var run in runs)
        {
            var font = GetFont(style?.FontFamily ?? FontFamilies.Helvetica,
                run.FontSize ?? cellStyle.FontSize ?? table.DataFontSize ?? PdfDefaults.TableDataFontSize,
                (run.IsBold ?? cellStyle.IsBold ?? row.IsBold ? XFontStyle.Bold : XFontStyle.Regular)
                | (run.IsItalic == true ? XFontStyle.Italic : XFontStyle.Regular));
            XBrush brush = run.Color != null ? GetBrush(run.Color) : cellBrush;

            if (run.BackgroundColor != null)
            {
                AddChip(gfx, run, font, brush, maxWidth, lines, ref lineWidth);
                continue;
            }

            var parts = (run.Text ?? string.Empty).Replace("\r\n", "\n").Split('\n');
            for (var p = 0; p < parts.Length; p++)
            {
                if (p > 0)
                {
                    lines.Add(new List<Segment>());
                    lineWidth = 0;
                }

                // Words with the spaces before them, so the spacing of a run is kept.
                foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(parts[p], @"\s*\S+|\s+$"))
                {
                    var text = lines[^1].Count == 0 ? match.Value.TrimStart() : match.Value;
                    if (text.Length == 0)
                        continue;

                    var width = TextMeasure.Width(gfx, text, font);
                    if (lineWidth + width > maxWidth && lines[^1].Count > 0)
                    {
                        lines.Add(new List<Segment>());
                        text = text.TrimStart();
                        width = TextMeasure.Width(gfx, text, font);
                        lineWidth = 0;
                    }

                    lines[^1].Add(new Segment(text, font, brush, width, run));
                    lineWidth += width;
                }
            }
        }

        return lines;
    }

    private static TableCellStyle? CellStyleAt(TableRow row, int index)
    {
        return row.CellStyles != null && index < row.CellStyles.Count ? row.CellStyles[index] : null;
    }

    /// <summary>The font of a cell: bold when its style says so, otherwise when its row is bold.</summary>
    private XFont CellFont(TableElement table, TableRow row, TableCellStyle? cellStyle, ResolvedStyle? style)
    {
        var bold = cellStyle?.IsBold ?? row.IsBold;
        return GetFont(style?.FontFamily ?? FontFamilies.Helvetica,
            cellStyle?.FontSize ?? table.DataFontSize ?? PdfDefaults.TableDataFontSize,
            bold ? XFontStyle.Bold : XFontStyle.Regular);
    }

    private readonly Dictionary<(string Family, double Size, XFontStyle Style), XFont> _fonts = new();
    private readonly Dictionary<string, XSolidBrush> _brushes = new();
    private XSolidBrush? _defaultTextBrush;

    /// <summary>
    ///     Fonts and brushes are made once per renderer (one generation) instead of once per cell;
    ///     neither is changed after it is made.
    /// </summary>
    private XFont GetFont(string family, double size, XFontStyle style)
    {
        if (!_fonts.TryGetValue((family, size, style), out var font))
            _fonts[(family, size, style)] = font = new XFont(family, size, style);
        return font;
    }

    /// <summary>The brush of a text color; black when there is none.</summary>
    private XSolidBrush GetBrush(string? color)
    {
        if (color == null)
            return _defaultTextBrush ??= new XSolidBrush(XColors.Black);

        if (!_brushes.TryGetValue(color, out var brush))
            _brushes[color] = brush = new XSolidBrush(ColorParser.Parse(color, XColors.Black));
        return brush;
    }

    /// <summary>The width the text of a cell wraps in; a badge keeps room for its padding.</summary>
    private static double TextWidth(double columnWidth, double cellPadding, TableCellStyle? cellStyle)
    {
        var inset = (cellStyle?.Badge == true ? BadgeInset(cellStyle) + BadgePaddingX : 0) + Indent(cellStyle);
        return Math.Max(1, columnWidth - cellPadding * 2 - inset);
    }

    private static double Indent(TableCellStyle? cellStyle) => UnitConverter.ToPoints(cellStyle?.Indent, 0);

    /// <summary>Where the text of a badge starts: after its padding and its dot.</summary>
    private static double BadgeInset(TableCellStyle? cellStyle) =>
        cellStyle?.Badge != true ? 0 : BadgePaddingX + (cellStyle.DotColor != null ? DotSize + DotGap : 0);

    /// <summary>A cell always has at least one line, so an empty cell still has the height of a row.</summary>
    private static List<string> WrapCell(XGraphics gfx, string? text, XFont font, double maxWidth)
    {
        var lines = TextWrapper.Wrap(gfx, text, font, maxWidth);
        if (lines.Count == 0)
            lines.Add(string.Empty);
        return lines;
    }

    private static double GetDataCellPadding(TableElement table)
    {
        var dataFontSize = table.DataFontSize ?? PdfDefaults.TableDataFontSize;
        var scale = dataFontSize / PdfDefaults.TableDataFontSize;

        return Math.Max(1d, DefaultCellPadding * scale);
    }

    private static XPen? ResolveBorderPen(BorderStyle? borders, bool noBorders = false)
    {
        if (noBorders)
            return null;

        if (borders == null)
            return new XPen(XColors.LightGray, PdfDefaults.BorderWidth);

        var color = ColorParser.Parse(borders.Color, XColors.LightGray);
        var width = UnitConverter.ToPoints(borders.Width, PdfDefaults.BorderWidth);
        return new XPen(color, width);
    }

    private static XStringFormat GetCellFormat(string? alignment)
    {
        var format = new XStringFormat { LineAlignment = XLineAlignment.Center };
        format.Alignment = alignment?.ToLowerInvariant() switch
        {
            Alignments.Center => XStringAlignment.Center,
            Alignments.Right => XStringAlignment.Far,
            _ => XStringAlignment.Near
        };
        return format;
    }
}
