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
    /// <summary>
    ///     The image of each source, or null for a PDF file. Looked up by reference first: a source is often
    ///     a data URI of megabytes, shared by every copy of its element, and hashing it on every lookup cost
    ///     more than drawing the image.
    /// </summary>
    private readonly Dictionary<string, XImage?> _imagesBySourceInstance = new(ReferenceEqualityComparer.Instance);

    private readonly Dictionary<string, XImage?> _images = new();

    public double MeasureHeight(ImageElement element, double availableWidth)
    {
        var image = GetImage(element.Source);
        if (image == null)
        {
            using var form = XImage.FromFile(element.Source);
            return CalculateDimensions(form, element, availableWidth).Height;
        }

        return CalculateDimensions(image, element, availableWidth).Height;
    }

    public double Render(XGraphics gfx, ImageElement element, double x, double y, double availableWidth)
    {
        var image = GetImage(element.Source);

        // A page of a PDF file (XPdfForm) is imported as a form; keep the per-use load it always had.
        if (image == null)
        {
            using var form = XImage.FromFile(element.Source);
            return Draw(gfx, form, element, x, y, availableWidth);
        }

        return Draw(gfx, image, element, x, y, availableWidth);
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

    private XImage? GetImage(string source)
    {
        if (_imagesBySourceInstance.TryGetValue(source, out var image))
            return image;

        if (!_images.TryGetValue(source, out image))
        {
            image = IsPdfFile(source) ? null : XImage.FromImageSource(LazyImageSource.Create(source));
            _images[source] = image;
        }

        _imagesBySourceInstance[source] = image;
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
    ///     when PdfSharpCore asks for them, releasing them right after. A PNG becomes a 32-bit bitmap (kept
    ///     lossless, with its transparency), as with PdfSharpCore's own ImageSharp source. A colour JPEG goes
    ///     into the PDF as it is: no decoding, no loss and no time spent. Anything else is re-encoded as a
    ///     JPEG of quality 75, as PdfSharpCore does.
    /// </summary>
    private sealed class LazyImageSource : ImageSource.IImageSource
    {
        private const int JpegQuality = 75;

        private readonly Func<Stream> _open;
        private readonly bool _passThrough;

        private LazyImageSource(Func<Stream> open, string name, int width, int height, bool transparent,
            bool passThrough)
        {
            _open = open;
            _passThrough = passThrough;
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

            var passThrough = false;
            if (format is JpegFormat)
                using (var stream = open())
                    passThrough = JpegPassThrough.CanPassThrough(stream);

            return new LazyImageSource(open, "*" + Guid.NewGuid().ToString("B"), info.Width, info.Height,
                format is PngFormat, passThrough);
        }

        public void SaveAsJpeg(MemoryStream ms)
        {
            using var stream = _open();
            if (_passThrough)
            {
                stream.CopyTo(ms);
                return;
            }

            using var image = Image.Load<Rgb24>(stream);
            // Always a colour JPEG: the PDF stores it as DeviceRGB. Without a colour type ImageSharp keeps
            // the one of the source, and a greyscale JPEG stayed a one-component JPEG labelled RGB.
            image.SaveAsJpeg(ms, new JpegEncoder { Quality = JpegQuality, ColorType = JpegColorType.YCbCrRatio420 });
        }

        public void SaveAsPdfBitmap(MemoryStream ms)
        {
            using var stream = _open();
            using var image = Image.Load<Rgba32>(stream);
            image.Save(ms, new BmpEncoder { BitsPerPixel = BmpBitsPerPixel.Pixel32 });
        }
    }
}

/// <summary>Which JPEGs go into the PDF as they are.</summary>
internal static class JpegPassThrough
{
    /// <summary>
    ///     Whether a JPEG can go into the PDF unchanged. PdfSharpCore stores every JPEG with the colour
    ///     space DeviceRGB, so only a JPEG with three components (YCbCr, or RGB with an Adobe marker that
    ///     says so) of 8 bits is passed through, and only a baseline or progressive one, which every PDF
    ///     reader decodes. Greyscale, CMYK, 12-bit, lossless and arithmetic-coded JPEGs are re-encoded.
    /// </summary>
    internal static bool CanPassThrough(Stream jpeg)
    {
        if (jpeg.ReadByte() != 0xFF || jpeg.ReadByte() != 0xD8)
            return false;

        while (true)
        {
            var b = jpeg.ReadByte();
            if (b < 0)
                return false;
            if (b != 0xFF)
                continue;

            int marker;
            do marker = jpeg.ReadByte();
            while (marker == 0xFF);

            if (marker < 0 || marker == 0xD9 || marker == 0xDA)
                return false; // end of image or start of scan before a frame header
            if (marker == 0x00 || marker == 0x01 || marker is >= 0xD0 and <= 0xD7)
                continue; // no length follows

            var high = jpeg.ReadByte();
            var low = jpeg.ReadByte();
            if (high < 0 || low < 0)
                return false;
            var length = (high << 8) | low;
            if (length < 2)
                return false;

            if (marker is 0xC0 or 0xC1 or 0xC2)
            {
                var header = new byte[6];
                if (jpeg.Read(header, 0, 6) != 6)
                    return false;

                var precision = header[0];
                var height = (header[1] << 8) | header[2];
                var components = header[5];
                return precision == 8 && height > 0 && components == 3;
            }

            if (marker is >= 0xC3 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                return false; // lossless, hierarchical or arithmetic-coded frame

            for (var skip = length - 2; skip > 0; skip--)
                if (jpeg.ReadByte() < 0)
                    return false;
        }
    }
}
