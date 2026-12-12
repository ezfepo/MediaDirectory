using System.Globalization;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Jpeg;
using MetadataExtractor.Formats.Png;

namespace PictureDirectory;

/// <summary>The bits of embedded metadata the organizer cares about, read once per file.</summary>
internal sealed record MediaMetadata(DateTime? DateTaken, string? CameraMake, string? CameraModel, int Width, int Height)
{
    public static readonly MediaMetadata Empty = new(null, null, null, 0, 0);

    public bool HasCameraInfo => !string.IsNullOrWhiteSpace(CameraMake) || !string.IsNullOrWhiteSpace(CameraModel);

    public int LongestSide => Math.Max(Width, Height);

    public static MediaMetadata Read(string filePath)
    {
        try
        {
            IReadOnlyList<MetadataExtractor.Directory> directories = ImageMetadataReader.ReadMetadata(filePath);
            ExifSubIfdDirectory? subIfd = directories.OfType<ExifSubIfdDirectory>().FirstOrDefault();
            ExifIfd0Directory? ifd0 = directories.OfType<ExifIfd0Directory>().FirstOrDefault();

            DateTime? dateTaken = ParseExifDate(subIfd?.GetString(ExifDirectoryBase.TagDateTimeOriginal));
            string? make = ifd0?.GetString(ExifDirectoryBase.TagMake);
            string? model = ifd0?.GetString(ExifDirectoryBase.TagModel);
            (int width, int height) = ReadDimensions(directories, subIfd);

            return new MediaMetadata(dateTaken, make, model, width, height);
        }
        catch (Exception)
        {
            // No readable metadata (unsupported format, corrupt file, locked file...): fall back to nothing.
            return Empty;
        }
    }

    private static DateTime? ParseExifDate(string? dateText)
    {
        if (dateText is null || dateText.Length < 10)
        {
            return null;
        }

        return DateTime.TryParseExact(dateText[..10], "yyyy:MM:dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out DateTime parsed)
            ? parsed
            : null;
    }

    private static (int Width, int Height) ReadDimensions(IReadOnlyList<MetadataExtractor.Directory> directories, ExifSubIfdDirectory? subIfd)
    {
        if (directories.OfType<JpegDirectory>().FirstOrDefault() is { } jpeg &&
            jpeg.TryGetInt32(JpegDirectory.TagImageWidth, out int jw) && jpeg.TryGetInt32(JpegDirectory.TagImageHeight, out int jh))
        {
            return (jw, jh);
        }

        if (directories.OfType<PngDirectory>().FirstOrDefault() is { } png &&
            png.TryGetInt32(PngDirectory.TagImageWidth, out int pw) && png.TryGetInt32(PngDirectory.TagImageHeight, out int ph))
        {
            return (pw, ph);
        }

        if (subIfd is not null &&
            subIfd.TryGetInt32(ExifDirectoryBase.TagExifImageWidth, out int ew) && subIfd.TryGetInt32(ExifDirectoryBase.TagExifImageHeight, out int eh))
        {
            return (ew, eh);
        }

        return (0, 0);
    }
}
