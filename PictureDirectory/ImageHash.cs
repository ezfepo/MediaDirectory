using System.Runtime.InteropServices;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace PictureDirectory;

/// <summary>Perceptual "difference hash" (dHash) of an image: 64 bits that survive resizing and recompression.</summary>
internal static class ImageHash
{
    private const int OrientationTag = 0x0112;

    /// <summary>The eight ways a picture can be turned: 4 rotations, each with and without a mirror.</summary>
    private static readonly RotateFlipType[] Orientations =
    [
        RotateFlipType.RotateNoneFlipNone, RotateFlipType.Rotate90FlipNone, RotateFlipType.Rotate180FlipNone, RotateFlipType.Rotate270FlipNone,
        RotateFlipType.RotateNoneFlipX, RotateFlipType.Rotate90FlipX, RotateFlipType.Rotate180FlipX, RotateFlipType.Rotate270FlipX,
    ];

    /// <summary>
    /// Returns the displayed dimensions (EXIF rotation applied) and eight hashes: the picture as shown, then
    /// the hash it would have rotated and/or mirrored. Comparing against all eight finds copies that were
    /// turned (WhatsApp often bakes the rotation into the pixels). Null when the file cannot be decoded.
    /// </summary>
    public static (ulong[] Hashes, int Width, int Height)? Compute(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using Image image = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: false);

            RotateFlipType exif = ReadRotation(image);
            bool quarterTurn = exif is RotateFlipType.Rotate90FlipNone or RotateFlipType.Rotate270FlipNone;
            int width = quarterTurn ? image.Height : image.Width;
            int height = quarterTurn ? image.Width : image.Height;

            // The hash stretches the picture to a fixed grid whatever its shape, so turning the stretched
            // square is the same as stretching the turned picture.
            using Bitmap square = Resize(image, GridSize, GridSize);
            square.RotateFlip(exif);

            var hashes = new ulong[Orientations.Length];
            for (int i = 0; i < Orientations.Length; i++)
            {
                using var turned = (Bitmap)square.Clone();
                turned.RotateFlip(Orientations[i]);
                using Bitmap small = Resize(turned, 9, 8);
                hashes[i] = DifferenceHash(small);
            }

            return (hashes, width, height);
        }
        catch (Exception ex) when (ex is ArgumentException or OutOfMemoryException or IOException or UnauthorizedAccessException or ExternalException)
        {
            return null;
        }
    }

    private const int GridSize = 72;

    private static ulong DifferenceHash(Bitmap small)
    {
        ulong hash = 0;
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                hash <<= 1;
                if (Luminance(small.GetPixel(x, y)) < Luminance(small.GetPixel(x + 1, y)))
                {
                    hash |= 1;
                }
            }
        }

        return hash;
    }

    private static Bitmap Resize(Image source, int width, int height)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using Graphics graphics = Graphics.FromImage(bitmap);
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.CompositingMode = CompositingMode.SourceCopy;
        graphics.DrawImage(source, new Rectangle(0, 0, width, height));
        return bitmap;
    }

    private static double Luminance(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;

    internal static RotateFlipType ReadRotation(Image image)
    {
        if (!image.PropertyIdList.Contains(OrientationTag))
        {
            return RotateFlipType.RotateNoneFlipNone;
        }

        byte[]? value = image.GetPropertyItem(OrientationTag)?.Value;
        return value is { Length: >= 2 } ? BitConverter.ToUInt16(value, 0) switch
        {
            3 => RotateFlipType.Rotate180FlipNone,
            6 => RotateFlipType.Rotate90FlipNone,
            8 => RotateFlipType.Rotate270FlipNone,
            _ => RotateFlipType.RotateNoneFlipNone,
        } : RotateFlipType.RotateNoneFlipNone;
    }
}
