using PdfSharpCore.Pdf;
using PdfSharpCore.Pdf.Advanced;
using PdfSharpCore.Pdf.IO;
using R4PDF.Models;
using R4PDF.Models.Elements;
using R4PDF.Rendering;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;

namespace R4PDF.Tests;

/// <summary>A colour JPEG goes into the PDF as it is; other JPEGs are re-encoded as before.</summary>
public class JpegPassThroughTests
{
    /// <summary>A JPEG of noise, which Flate cannot make smaller, so the PDF stores it as plain DCTDecode.</summary>
    private static byte[] NoiseJpeg(JpegColorType colorType = JpegColorType.YCbCrRatio420, int width = 64, int height = 48)
    {
        var random = new Random(3);
        using var image = new Image<Rgb24>(width, height);
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            image[x, y] = new Rgb24((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));

        using var stream = new MemoryStream();
        image.SaveAsJpeg(stream, new JpegEncoder { Quality = 90, ColorType = colorType });
        return stream.ToArray();
    }

    private static bool CanPassThrough(byte[] jpeg) => JpegPassThrough.CanPassThrough(new MemoryStream(jpeg));

    /// <summary>The JPEG with the byte at an offset from its first frame header (SOF0) changed.</summary>
    private static byte[] PatchFrame(byte[] jpeg, int offset, byte value)
    {
        var patched = (byte[])jpeg.Clone();
        for (var i = 2; i < patched.Length - 1; i++)
            if (patched[i] == 0xFF && patched[i + 1] == 0xC0)
            {
                patched[i + offset] = value;
                return patched;
            }

        throw new InvalidOperationException("no baseline frame header");
    }

    [Fact]
    public void ColourJpeg_BaselineOrProgressive_PassesThrough()
    {
        var jpeg = NoiseJpeg();

        Assert.True(CanPassThrough(jpeg));
        Assert.True(CanPassThrough(PatchFrame(jpeg, 1, 0xC2)), "progressive");
        Assert.True(CanPassThrough(PatchFrame(jpeg, 1, 0xC1)), "extended sequential");
    }

    [Fact]
    public void OtherJpegs_AreReEncoded()
    {
        var jpeg = NoiseJpeg();

        Assert.False(CanPassThrough(NoiseJpeg(JpegColorType.Luminance)), "greyscale");
        Assert.False(CanPassThrough(PatchFrame(jpeg, 9, 4)), "four components (CMYK)");
        Assert.False(CanPassThrough(PatchFrame(jpeg, 4, 12)), "12-bit");
        Assert.False(CanPassThrough(PatchFrame(jpeg, 1, 0xC9)), "arithmetic coding");
        Assert.False(CanPassThrough(PatchFrame(jpeg, 1, 0xC3)), "lossless");
        Assert.False(CanPassThrough(new byte[] { 0x89, 0x50, 0x4E, 0x47 }), "no JPEG");
        Assert.False(CanPassThrough(jpeg[..20]), "cut off before the frame header");
    }

    private static (byte[] Data, string Filter, int Width, int Height) StoredImage(byte[] jpeg)
    {
        var template = new PdfTemplate
        {
            Pages =
            {
                new PageDefinition
                {
                    Body = new SectionDefinition
                    {
                        Elements = { new ImageElement { Source = "data:image/jpeg;base64," + Convert.ToBase64String(jpeg) } }
                    }
                }
            }
        };

        using var document = PdfReader.Open(new MemoryStream(new PdfGenerator().Generate(template)), PdfDocumentOpenMode.Import);
        var xobjects = document.Pages[0].Resources.Elements.GetDictionary("/XObject")!;
        var image = (PdfDictionary)((PdfReference)xobjects.Elements.Values.Single()).Value;
        return (image.Stream.Value, image.Elements.GetName("/Filter"), image.Elements.GetInteger("/Width"),
            image.Elements.GetInteger("/Height"));
    }

    [Fact]
    public void ColourJpeg_IsStoredInThePdfByteForByte()
    {
        var jpeg = NoiseJpeg();

        var stored = StoredImage(jpeg);

        Assert.Equal("/DCTDecode", stored.Filter);
        Assert.Equal(jpeg, stored.Data);
        Assert.Equal((64, 48), (stored.Width, stored.Height));
    }

    [Fact]
    public void GreyscaleJpeg_IsStoredAsAColourJpeg()
    {
        var jpeg = NoiseJpeg(JpegColorType.Luminance);

        var stored = StoredImage(jpeg);

        Assert.Equal("/DCTDecode", stored.Filter);
        Assert.NotEqual(jpeg, stored.Data);
        Assert.True(CanPassThrough(stored.Data), "the re-encoded JPEG has three components, as DeviceRGB needs");
        Assert.Equal((64, 48), (stored.Width, stored.Height));
    }
}
