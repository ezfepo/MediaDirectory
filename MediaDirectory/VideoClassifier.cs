using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MediaDirectory;

/// <summary>What was seen in a video: its shape and the letters and digits Windows OCR read in most of the frames looked at.</summary>
internal sealed record VideoContent(int Width, int Height, int TextCharacters);

/// <summary>
/// Finds the videos received by WhatsApp that nobody filmed: WhatsApp's own tips, ads, flyers and TikToks. Only names with
/// "-WA0001" are looked at: signs and screens in the person's own recordings would fool the OCR. Measured on a real library:
/// all 67 <c>null-...-WA</c> videos and all 12 of 1080x1080 were promotions or ads (WhatsApp shrinks what people send, so
/// that size is rare), and text in most frames marked 58 of 343 random ones, hardly ever a family video, and none of 30 from a camera.
/// </summary>
internal static partial class VideoClassifier
{
    /// <summary>Where in the video the frames are taken; not at the very end, often a logo without text.</summary>
    internal static readonly double[] FramePositions = [0.1, 0.5, 0.7];

    /// <summary>Side of WhatsApp's own square videos.</summary>
    private const int PromotionSide = 1080;

    [GeneratedRegex(@"-WA\d+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WhatsAppSuffix();

    /// <summary>Whether a video came by WhatsApp, by its name.</summary>
    public static bool IsFromWhatsApp(string fileName) => WhatsAppSuffix().IsMatch(fileName);

    /// <summary>Whether a video has to be read to tell: it came by WhatsApp and its name does not say it is a promotion.</summary>
    public static bool NeedsReading(string fileName) => IsFromWhatsApp(fileName) && PromotionReason(fileName, null) is null;

    /// <summary>Why a video is surely a promotion, or null. The name alone can tell, when its content was not read.</summary>
    public static string? PromotionReason(string fileName, VideoContent? content)
    {
        if (!IsFromWhatsApp(fileName))
        {
            return null;
        }

        if (fileName.StartsWith("null-", StringComparison.OrdinalIgnoreCase))
        {
            return "WhatsApp promotion (null- name)";
        }

        return content is { Width: PromotionSide, Height: PromotionSide } ? $"square promotion video ({PromotionSide}x{PromotionSide})" : null;
    }

    /// <summary>Why a video should be looked at (it may be a family video with a caption), or null.</summary>
    public static string? ReviewReason(string fileName, VideoContent? content) =>
        IsFromWhatsApp(fileName) && content is { TextCharacters: >= ClassifierResult.TextGreyZoneWithoutFaces }
            ? $"text in the video ({content.TextCharacters} characters)"
            : null;

    /// <summary>
    /// Reads the shape and the text of a video; null when ffmpeg cannot read it. The text is the middle value of the frames,
    /// so that a sign that passes by in one of them does not count.
    /// </summary>
    /// <param name="readText">Counts the letters and digits in an encoded picture (null when it cannot); null to read only the shape.</param>
    public static async Task<VideoContent?> ReadAsync(string path, Func<byte[], Task<int?>>? readText, CancellationToken token = default)
    {
        try
        {
            VideoInfo info = await VideoCompressor.ProbeAsync(path, VideoCompressor.DefaultMbps, token);
            if (info.State == VideoState.Unreadable)
            {
                return null;
            }

            if (readText is null || info is { Width: PromotionSide, Height: PromotionSide })
            {
                return new(info.Width, info.Height, 0); // the shape decides, or it is all that was asked
            }

            List<int> texts = [];
            foreach (double position in FramePositions)
            {
                byte[]? frame = await VideoSimilarity.FfmpegOutput(FrameArguments(path, info.Seconds * position), token);
                token.ThrowIfCancellationRequested(); // a frame cut short is not a video without text
                texts.Add(frame is { Length: > 0 } ? await readText(frame) ?? 0 : 0);
            }

            texts.Sort();
            return new(info.Width, info.Height, texts[texts.Count / 2]);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            return null; // no ffmpeg, or the file is locked: sorted by its date, as before
        }
    }

    internal static List<string> FrameArguments(string path, double seconds) =>
    [
        "-v", "error", "-ss", seconds.ToString("0.###", CultureInfo.InvariantCulture), "-i", path, "-frames:v", "1",
        "-vf", "scale=1280:1280:force_original_aspect_ratio=decrease", "-f", "image2pipe", "-c:v", "mjpeg", "-q:v", "2", "-",
    ];
}
