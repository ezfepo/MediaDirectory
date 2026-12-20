using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace PictureDirectory;

/// <summary>
/// Decodes pictures with the Windows imaging codecs (WIC). They scale JPEGs down while decoding, which is much
/// faster than decoding the whole picture, and read HEIC and WebP when their Windows extensions are installed.
/// The EXIF rotation is applied.
/// </summary>
internal static class WicImage
{
    /// <summary>
    /// The picture stretched to <paramref name="side"/> x <paramref name="side"/> gray pixels, and its displayed
    /// dimensions. Null when it cannot be decoded.
    /// </summary>
    public static async Task<(byte[] Gray, int Width, int Height)?> ReadGrayAsync(string path, int side, CancellationToken token = default)
    {
        try
        {
            using IRandomAccessStream stream = await OpenAsync(path, token).ConfigureAwait(false);
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream).AsTask(token).ConfigureAwait(false);
            byte[] bgra = await DecodeAsync(decoder, (uint)side, (uint)side, token).ConfigureAwait(false);

            var gray = new byte[side * side];
            for (int i = 0; i < gray.Length; i++)
            {
                gray[i] = Luminance(bgra[i * 4 + 2], bgra[i * 4 + 1], bgra[i * 4]);
            }

            return (gray, (int)decoder.OrientedPixelWidth, (int)decoder.OrientedPixelHeight);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null; // not a picture, a codec that is not installed, gone or locked
        }
    }

    /// <summary>A thumbnail whose longest side is at most <paramref name="maxSide"/>, turned as it is shown. Null when it cannot be decoded.</summary>
    public static async Task<Bitmap?> ThumbnailAsync(string path, int maxSide, CancellationToken token = default)
    {
        try
        {
            using IRandomAccessStream stream = await OpenAsync(path, token).ConfigureAwait(false);
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream).AsTask(token).ConfigureAwait(false);

            // The scale is given in stored pixels; the EXIF rotation is applied afterwards.
            double scale = Math.Min(1.0, (double)maxSide / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
            uint width = Math.Max(1u, (uint)Math.Round(decoder.PixelWidth * scale));
            uint height = Math.Max(1u, (uint)Math.Round(decoder.PixelHeight * scale));
            byte[] bgra = await DecodeAsync(decoder, width, height, token).ConfigureAwait(false);

            bool turned = decoder.OrientedPixelWidth != decoder.PixelWidth;
            (int w, int h) = turned ? ((int)height, (int)width) : ((int)width, (int)height);
            return ToBitmap(bgra, w, h);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// The whole file in memory. Much faster than handing WIC a <see cref="FileStream"/> through
    /// <c>AsRandomAccessStream</c>, which it reads in many small marshalled pieces (measured: 80 against 140 ms per 6 MP photo).
    /// </summary>
    private static async Task<IRandomAccessStream> OpenAsync(string path, CancellationToken token)
    {
        byte[] bytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
        var stream = new InMemoryRandomAccessStream();
        try
        {
            await stream.WriteAsync(bytes.AsBuffer()).AsTask(token).ConfigureAwait(false);
            stream.Seek(0);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    internal static byte Luminance(byte r, byte g, byte b) => (byte)Math.Round(0.299 * r + 0.587 * g + 0.114 * b);

    private static async Task<byte[]> DecodeAsync(BitmapDecoder decoder, uint width, uint height, CancellationToken token)
    {
        var transform = new BitmapTransform { ScaledWidth = width, ScaledHeight = height, InterpolationMode = BitmapInterpolationMode.Fant };
        PixelDataProvider data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(token).ConfigureAwait(false);
        return data.DetachPixelData();
    }

    private static Bitmap ToBitmap(byte[] bgra, int width, int height)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        BitmapData locked = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try
        {
            for (int y = 0; y < height; y++)
            {
                Marshal.Copy(bgra, y * width * 4, locked.Scan0 + y * locked.Stride, width * 4);
            }
        }
        finally
        {
            bitmap.UnlockBits(locked);
        }

        return bitmap;
    }
}
