using PdfSharpCore.Drawing;

namespace R4PDF.Rendering;

/// <summary>
///     Word wrapping of paragraphs and table cells. Lines break between words; a word that is wider
///     than a line on its own (a file name, an identifier, a URL) is broken inside, after a separator
///     such as "_", "-" or "/" when there is one, so it never runs over the edge of its column.
/// </summary>
internal static class TextWrapper
{
    private static readonly char[] BreakAfter = { '_', '-', '/', '\\', '.', ',', ';', ':', '|', '@' };

    /// <summary>
    ///     The lines of <paramref name="text" /> within <paramref name="maxWidth" />. A newline starts a new
    ///     line and an empty paragraph gives an empty line; empty text gives no lines.
    /// </summary>
    internal static List<string> Wrap(XGraphics gfx, string? text, XFont font, double maxWidth)
    {
        var lines = new List<string>();
        if (string.IsNullOrEmpty(text))
            return lines;

        foreach (var paragraph in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(paragraph))
            {
                lines.Add(string.Empty);
                continue;
            }

            WrapParagraph(gfx, paragraph, font, maxWidth, lines);
        }

        return lines;
    }

    /// <summary>
    ///     How close to the edge a summed width must come before the line is measured as a whole; far
    ///     above the rounding of a sum, far below anything visible.
    /// </summary>
    private const double EdgeTolerance = 1e-6;

    /// <summary>
    ///     Breaks a paragraph into lines. The width of a line is the sum of its words and the spaces
    ///     between them, each measured once: PdfSharpCore measures a string as the sum of its characters
    ///     (no kerning), so this is the width of the whole line. Only when a line comes within rounding
    ///     of the edge is it measured as a whole, so the lines are exactly those of measuring every line.
    /// </summary>
    private static void WrapParagraph(XGraphics gfx, string paragraph, XFont font, double maxWidth, List<string> lines)
    {
        var line = new System.Text.StringBuilder();
        var lineWidth = 0d;
        var spaceWidth = -1d;

        foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var wordWidth = gfx.MeasureString(word, font).Width;

            if (line.Length > 0)
            {
                if (spaceWidth < 0)
                    spaceWidth = gfx.MeasureString(" ", font).Width;

                var width = lineWidth + spaceWidth + wordWidth;
                var fits = Math.Abs(width - maxWidth) > EdgeTolerance
                    ? width <= maxWidth
                    : Fits(gfx, $"{line} {word}", font, maxWidth);
                if (fits)
                {
                    line.Append(' ').Append(word);
                    lineWidth = width;
                    continue;
                }

                lines.Add(line.ToString());
                line.Clear();
                lineWidth = 0;
            }

            if (wordWidth <= maxWidth)
            {
                line.Append(word);
                lineWidth = wordWidth;
                continue;
            }

            var rest = BreakWord(gfx, word, font, maxWidth, lines);
            line.Append(rest);
            lineWidth = gfx.MeasureString(rest, font).Width;
        }

        if (line.Length > 0)
            lines.Add(line.ToString());
    }

    /// <summary>
    ///     Adds the full lines of a word that does not fit a line on its own and returns the rest, which
    ///     the next word may still join.
    /// </summary>
    private static string BreakWord(XGraphics gfx, string word, XFont font, double maxWidth, List<string> lines)
    {
        var rest = word;
        while (!Fits(gfx, rest, font, maxWidth))
        {
            var length = FittingLength(gfx, rest, font, maxWidth);

            // Break after a separator in the second half of the piece; earlier would waste the line.
            var separator = rest.LastIndexOfAny(BreakAfter, length - 1);
            if (separator >= length / 2 && separator < rest.Length - 1)
                length = separator + 1;

            lines.Add(rest[..length]);
            rest = rest[length..];
        }

        return rest;
    }

    /// <summary>The number of leading characters that fit, at least one so wrapping always progresses.</summary>
    private static int FittingLength(XGraphics gfx, string text, XFont font, double maxWidth)
    {
        int low = 1, high = text.Length;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (Fits(gfx, text[..middle], font, maxWidth))
                low = middle;
            else
                high = middle - 1;
        }

        return low;
    }

    private static bool Fits(XGraphics gfx, string text, XFont font, double maxWidth)
    {
        return gfx.MeasureString(text, font).Width <= maxWidth;
    }
}
