using System.Collections.Concurrent;
using PdfSharpCore.Drawing;

namespace R4PDF.Rendering;

/// <summary>
///     The width of a single line of text, the same to the last bit as <see cref="XGraphics.MeasureString(string, XFont)" />,
///     without its cost. PdfSharpCore takes a global lock and looks up the font by a string key on every call,
///     which made it the largest cost of laying out a table. Its width is the sum of the glyph widths in font
///     units, scaled to the size of the font, plus a fixed amount per character when bold is simulated.
///     This class learns the glyph width of each character once per typeface (by measuring it alone) and
///     repeats that sum and the same arithmetic. Text with a control character (a newline, a tab) is left
///     to PdfSharpCore.
/// </summary>
internal static class TextMeasure
{
    private static readonly ConcurrentDictionary<(string Family, XFontStyle Style), Typeface> Typefaces = new();

    public static double Width(XGraphics gfx, string text, XFont font)
    {
        if (text.Length == 0)
            return gfx.MeasureString(text, font).Width;

        var key = (font.FontFamily.Name, font.Style);
        if (!Typefaces.TryGetValue(key, out var typeface))
            typeface = Typefaces.GetOrAdd(key, new Typeface(gfx, font));
        if (!typeface.Matches(font))
            return gfx.MeasureString(text, font).Width;

        var units = 0;
        foreach (var c in text)
        {
            if (c < ' ')
                return gfx.MeasureString(text, font).Width;
            units += typeface.GlyphWidth(gfx, font, c);
        }

        var width = (double)units * font.Size / typeface.UnitsPerEm;
        if (typeface.SimulatesBold)
            width += (double)text.Length * font.Size * 0.02;
        return width;
    }

    private sealed class Typeface
    {
        private readonly int[] _latin = new int[0x250];
        private readonly ConcurrentDictionary<char, int> _other = new();

        public Typeface(XGraphics gfx, XFont font)
        {
            UnitsPerEm = font.Metrics.UnitsPerEm;
            Array.Fill(_latin, -1);

            // "x\nx" counts two characters but is as wide as one line: what it adds to "x" is the bold
            // simulation of one character, or nothing.
            SimulatesBold = gfx.MeasureString("x\nx", font).Width > gfx.MeasureString("x", font).Width;
        }

        public int UnitsPerEm { get; }
        public bool SimulatesBold { get; }

        public bool Matches(XFont font) => font.Metrics.UnitsPerEm == UnitsPerEm;

        public int GlyphWidth(XGraphics gfx, XFont font, char c)
        {
            if (c < _latin.Length)
            {
                var known = _latin[c];
                if (known < 0)
                    _latin[c] = known = Measure(gfx, font, c);
                return known;
            }

            if (!_other.TryGetValue(c, out var width))
                _other[c] = width = Measure(gfx, font, c);
            return width;
        }

        /// <summary>The width of one character in font units, recovered from its measured width.</summary>
        private int Measure(XGraphics gfx, XFont font, char c)
        {
            var width = gfx.MeasureString(c.ToString(), font).Width;
            if (SimulatesBold)
                width -= font.Size * 0.02;
            return (int)Math.Round(width * UnitsPerEm / font.Size);
        }
    }
}
