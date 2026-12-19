using System.Numerics;
using System.Text.RegularExpressions;

namespace PictureDirectory;

/// <summary>One image taken into account by the similarity search.</summary>
internal sealed record ImageEntry(string Path, long Size, int Width, int Height, ulong[] Hashes)
{
    /// <summary>Hash of the picture as it is shown; the rest of <see cref="Hashes"/> are its turned/mirrored versions.</summary>
    public ulong Hash => Hashes[0];

    public long Pixels => (long)Width * Height;

    public int LongestSide => Math.Max(Width, Height);
}

/// <summary>A lesser copy together with the image it is a copy of.</summary>
internal sealed record SimilarMatch(ImageEntry Keeper, ImageEntry Copy, int Distance);

/// <summary>
/// Decides which visually similar images are real copies (a resize or a recompression of the same
/// picture, e.g. the WhatsApp version of a photo) and which are different shots of the same scene.
/// Shots of one burst look almost identical to a perceptual hash, but they share dimensions and have
/// consecutive file numbers, so they never count as copies.
/// </summary>
internal static partial class SimilarityRules
{
    /// <summary>Largest dHash distance (of 64 bits) still considered "the same picture".</summary>
    public const int DefaultMaxDistance = 6;

    /// <summary>A copy must differ from its keeper by at least this fraction in dimensions or file size.</summary>
    public const double DefaultMinDifference = 0.20;

    /// <summary>Largest gap between two file numbers that still counts as one burst.</summary>
    private const int BurstNumberGap = 3;

    public static int Distance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);

    /// <summary>Smallest distance between <paramref name="a"/> as shown and any rotated/mirrored version of <paramref name="b"/>.</summary>
    public static int Distance(ImageEntry a, ImageEntry b)
    {
        int best = int.MaxValue;
        foreach (ulong variant in b.Hashes)
        {
            best = Math.Min(best, Distance(a.Hash, variant));
        }

        return best;
    }

    /// <summary>True when the smaller value is at least <paramref name="minDifference"/> below the larger one.</summary>
    public static bool DiffersBy(double a, double b, double minDifference)
    {
        double larger = Math.Max(a, b);
        return larger > 0 && Math.Min(a, b) <= larger * (1 - minDifference);
    }

    /// <summary>Same dimensions and file names that only differ in a nearby number (IMG_0412 / IMG_0413).</summary>
    public static bool IsBurst(ImageEntry a, ImageEntry b)
    {
        if (a.Width != b.Width || a.Height != b.Height)
        {
            return false;
        }

        Match first = TrailingNumber().Match(System.IO.Path.GetFileNameWithoutExtension(a.Path));
        Match second = TrailingNumber().Match(System.IO.Path.GetFileNameWithoutExtension(b.Path));
        if (!first.Success || !second.Success ||
            !string.Equals(first.Groups[1].Value, second.Groups[1].Value, StringComparison.OrdinalIgnoreCase) ||
            !long.TryParse(first.Groups[2].Value, out long x) || !long.TryParse(second.Groups[2].Value, out long y))
        {
            return false;
        }

        long gap = Math.Abs(x - y);
        return gap >= 1 && gap <= BurstNumberGap;
    }

    public static bool IsCopy(ImageEntry a, ImageEntry b, int maxDistance = DefaultMaxDistance, double minDifference = DefaultMinDifference) =>
        Distance(a, b) <= maxDistance &&
        !IsBurst(a, b) &&
        (DiffersBy(a.LongestSide, b.LongestSide, minDifference) || DiffersBy(a.Size, b.Size, minDifference));

    /// <summary>
    /// Walks the images from the best one (most pixels, then biggest file) down. Images in a reviewed folder
    /// (<see cref="IsInReviewedFolder"/>) are always kept. An image that is a copy of
    /// an already kept one becomes its lesser copy; any other image is kept. Every copy is compared directly
    /// with its keeper, so chains of "A looks like B, B looks like C" never pull in unrelated files.
    /// </summary>
    public static List<SimilarMatch> FindCopies(IEnumerable<ImageEntry> images, int maxDistance = DefaultMaxDistance,
        double minDifference = DefaultMinDifference, CancellationToken cancellationToken = default)
    {
        List<ImageEntry> ordered = [.. images
            .OrderByDescending(i => i.Pixels)
            .ThenByDescending(i => i.Size)
            .ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase)];

        List<ImageEntry> keepers = [];
        List<SimilarMatch> matches = [];

        foreach (ImageEntry image in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (IsInReviewedFolder(image.Path))
            {
                keepers.Add(image);
                continue;
            }

            SimilarMatch? best = null;
            foreach (ImageEntry keeper in keepers)
            {
                int distance = Distance(keeper, image);
                if (distance <= maxDistance && (best is null || distance < best.Distance) &&
                    IsCopy(keeper, image, maxDistance, minDifference))
                {
                    best = new SimilarMatch(keeper, image, distance);
                }
            }

            if (best is null)
            {
                keepers.Add(image);
            }
            else
            {
                matches.Add(best);
            }
        }

        return matches;
    }

    /// <summary>
    /// True for a file directly inside a day folder that has a description after its date
    /// (e.g. "2023-01-15 Birthday"): those were already reviewed, so nothing in them is ever set aside.
    /// </summary>
    public static bool IsInReviewedFolder(string path)
    {
        string folder = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(path) ?? "");
        return folder.Length > 10 &&
            DateTime.TryParseExact(folder[..10], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _) &&
            folder[10..].Trim(' ', '-', '_', '.').Length > 0;
    }

    [GeneratedRegex(@"^(.*?)(\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingNumber();
}
