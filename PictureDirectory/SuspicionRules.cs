using System.Text.RegularExpressions;

namespace PictureDirectory;

/// <param name="Text">Human-readable reason, written to the log.</param>
/// <param name="WeakSignal">
/// True for signals that real family photos often have too (no camera EXIF, low resolution). When the fine classifier finds faces in the picture, weak signals are ignored.
/// </param>
internal sealed record SuspicionReason(string Text, bool WeakSignal);

/// <summary>
/// Cheap heuristics that flag files which are often not "real" photos/videos (forwarded WhatsApp
/// media, screenshots, stickers...). Flagged files go to the review folder; nothing is deleted.
/// </summary>
internal static partial class SuspicionRules
{
    public const int LowResolutionLongestSide = 1000;

    private static readonly string[] StickerExtensions = [".webp", ".gif"];

    // "captura" and "pantalla" are deliberate: they match Spanish screenshot file names.
    private static readonly string[] ScreenshotMarkers =
    [
        "screenshot", "screen_shot", "screen shot", "screenrecord", "screen_recording", "captura", "pantalla"
    ];

    [GeneratedRegex(@"-WA\d+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WhatsAppSuffix();

    private static bool IsWhatsAppName(string fileName) =>
        WhatsAppSuffix().IsMatch(fileName) ||
        fileName.StartsWith("IMG-", StringComparison.OrdinalIgnoreCase) ||
        fileName.StartsWith("VID-", StringComparison.OrdinalIgnoreCase);

    private const double ScreenshotAspectRatio = 2.0;

    private static readonly HashSet<(int, int)> PhoneScreenSizes =
    [
        (1080, 2400), (1080, 2340), (1080, 2280), (1080, 2160), (720, 1600), (720, 1520),
        (1170, 2532), (1179, 2556), (1284, 2778), (1290, 2796), (1125, 2436), (1242, 2688), (828, 1792),
        (750, 1334), (1440, 3200), (1440, 3120), (1440, 2960),
    ];

    /// <summary>
    /// An image without camera EXIF shaped like a phone screen (very elongated, or a common screen
    /// resolution in either orientation) is almost always a screenshot, WhatsApp name or not.
    /// </summary>
    public static bool LooksLikeScreenshot(MediaMetadata metadata)
    {
        if (metadata.HasCameraInfo || metadata.Width <= 0 || metadata.Height <= 0)
        {
            return false;
        }

        int shortSide = Math.Min(metadata.Width, metadata.Height);
        return (double)metadata.LongestSide / shortSide >= ScreenshotAspectRatio ||
               PhoneScreenSizes.Contains((shortSide, metadata.LongestSide));
    }

    /// <summary>Taller than wide. Portrait screen shapes are also common for real (cropped) photos.</summary>
    public static bool IsPortrait(MediaMetadata metadata) => metadata.Height > metadata.Width;

    public static List<SuspicionReason> GetReasons(string fileName, bool isVideo, MediaMetadata metadata)
    {
        List<SuspicionReason> reasons = [];
        string extension = Path.GetExtension(fileName).ToLowerInvariant();

        if (StickerExtensions.Contains(extension))
        {
            reasons.Add(new($"sticker/animation format ({extension})", WeakSignal: false));
        }

        if (ScreenshotMarkers.Any(m => fileName.Contains(m, StringComparison.OrdinalIgnoreCase)))
        {
            reasons.Add(new("screenshot", WeakSignal: false));
        }

        // A WhatsApp name is neutral: WhatsApp strips EXIF and downsizes, so real family photos look
        // "weak" too. Weak signals only count together, and never for WhatsApp-named files.
        if (!isVideo && !IsWhatsAppName(fileName) &&
            !metadata.HasCameraInfo &&
            metadata.LongestSide is > 0 and < LowResolutionLongestSide)
        {
            reasons.Add(new("no camera data (EXIF)", WeakSignal: true));
            reasons.Add(new($"low resolution ({metadata.Width}x{metadata.Height})", WeakSignal: true));
        }

        return reasons;
    }
}
