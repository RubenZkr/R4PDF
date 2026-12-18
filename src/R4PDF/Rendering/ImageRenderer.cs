using MigraDocCore.DocumentObjectModel.MigraDoc.DocumentObjectModel.Shapes;
using PdfSharpCore.Drawing;
using PdfSharpCore.Pdf.IO;
using R4PDF.Models.Elements;
using R4PDF.Parsing;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;

namespace R4PDF.Rendering;

/// <summary>
///     Draws images. Each distinct source is read once per renderer: measuring needs only its size,
///     which is read from the header without decoding the pixels, and the pixels are decoded only when
///     the PDF takes the image in, once per document. Every use of a source shares one image name, so
///     a logo in the header of every page is stored in the PDF once.
/// </summary>
public class ImageRenderer
{
    private readonly Dictionary<string, XImage> _images = new();

    public double MeasureHeight(ImageElement element, double availableWidth)
    {
        if (IsPdfFile(element.Source))
        {
            using var form = XImage.FromFile(element.Source);
            return CalculateDimensions(form, element, availableWidth).Height;
        }

        return CalculateDimensions(GetImage(element), element, availableWidth).Height;
    }

    public double Render(XGraphics gfx, ImageElement element, double x, double y, double availableWidth)
    {
        // A page of a PDF file (XPdfForm) is imported as a form; keep the per-use load it always had.
        if (IsPdfFile(element.Source))
        {
            using var form = XImage.FromFile(element.Source);
            return Draw(gfx, form, element, x, y, availableWidth);
        }

        return Draw(gfx, GetImage(element), element, x, y, availableWidth);
    }

    private static double Draw(XGraphics gfx, XImage image, ImageElement element, double x, double y,
        double availableWidth)
    {
        var (targetWidth, targetHeight) = CalculateDimensions(image, element, availableWidth);

        // Handle alignment
        var drawX = x;
        if (element.Alignment?.Equals(Alignments.Center, StringComparison.OrdinalIgnoreCase) == true)
            drawX = x + (availableWidth - targetWidth) / 2;
        else if (element.Alignment?.Equals(Alignments.Right, StringComparison.OrdinalIgnoreCase) == true)
            drawX = x + availableWidth - targetWidth;

        gfx.DrawImage(image, drawX, y, targetWidth, targetHeight);

        return targetHeight;
    }

    private XImage GetImage(ImageElement element)
    {
        if (!_images.TryGetValue(element.Source, out var image))
        {
            image = XImage.FromImageSource(LazyImageSource.Create(element.Source));
            _images[element.Source] = image;
        }

        return image;
    }

    private static bool IsPdfFile(string source)
    {
        return !source.StartsWith("data:") && File.Exists(source) && PdfReader.TestPdfFile(source) > 0;
    }

    private static (double Width, double Height) CalculateDimensions(XImage image, ImageElement element,
        double availableWidth)
    {
        var targetWidth = element.Width != null ? UnitConverter.ToPoints(element.Width) : 0;
        var targetHeight = element.Height != null ? UnitConverter.ToPoints(element.Height) : 0;

        if (targetWidth == 0 && targetHeight == 0)
        {
            targetWidth = Math.Min(image.PointWidth, availableWidth);
            targetHeight = image.PointHeight * (targetWidth / image.PointWidth);
        }
        else if (targetWidth > 0 && targetHeight == 0 && element.MaintainAspectRatio)
        {
            targetHeight = image.PointHeight * (targetWidth / image.PointWidth);
        }
        else if (targetHeight > 0 && targetWidth == 0 && element.MaintainAspectRatio)
        {
            targetWidth = image.PointWidth * (targetHeight / image.PointHeight);
        }

        return (targetWidth, targetHeight);
    }

    /// <summary>
    ///     An image source that knows its size from the header of the file and decodes the pixels only
    ///     when PdfSharpCore asks for them, releasing them right after. It encodes the image the way
    ///     PdfSharpCore's own ImageSharp source does: a PNG as a 32-bit bitmap (kept lossless, with its
    ///     transparency), anything else as a JPEG of quality 75.
    /// </summary>
    private sealed class LazyImageSource : ImageSource.IImageSource
    {
        private const int JpegQuality = 75;

        private readonly Func<Stream> _open;

        private LazyImageSource(Func<Stream> open, string name, int width, int height, bool transparent)
        {
            _open = open;
            Name = name;
            Width = width;
            Height = height;
            Transparent = transparent;
        }

        public int Width { get; }
        public int Height { get; }

        /// <summary>The name the PDF stores the image under; the same name means the same image.</summary>
        public string Name { get; }

        public bool Transparent { get; }

        public static LazyImageSource Create(string source)
        {
            Func<Stream> open;
            if (source.StartsWith("data:"))
            {
                var commaIndex = source.IndexOf(',');
                if (commaIndex < 0)
                    throw new FormatException("Invalid base64 data URI for image.");

                var base64 = source[(commaIndex + 1)..].Replace(" ", "").Replace("\n", "").Replace("\r", "")
                    .Replace("\t", "");
                var bytes = Convert.FromBase64String(base64);
                open = () => new MemoryStream(bytes, false);
            }
            else if (File.Exists(source))
            {
                open = () => File.OpenRead(source);
            }
            else
            {
                throw new FileNotFoundException($"Image file not found: '{source}'");
            }

            IImageInfo? info;
            IImageFormat? format;
            using (var stream = open())
                info = Image.Identify(stream, out format);

            if (info == null || format == null)
                throw new FormatException("Unsupported or invalid image data.");

            return new LazyImageSource(open, "*" + Guid.NewGuid().ToString("B"), info.Width, info.Height,
                format is PngFormat);
        }

        public void SaveAsJpeg(MemoryStream ms)
        {
            using var stream = _open();
            using var image = Image.Load<Rgb24>(stream);
            image.SaveAsJpeg(ms, new JpegEncoder { Quality = JpegQuality });
        }

        public void SaveAsPdfBitmap(MemoryStream ms)
        {
            using var stream = _open();
            using var image = Image.Load<Rgba32>(stream);
            image.Save(ms, new BmpEncoder { BitsPerPixel = BmpBitsPerPixel.Pixel32 });
        }
    }
}
