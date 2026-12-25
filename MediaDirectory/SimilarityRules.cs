using System.Numerics;
using System.Text.RegularExpressions;

namespace MediaDirectory;

/// <summary>One image taken into account by the similarity search. <see cref="Contrast"/>: see <see cref="ImageHash.Contrast"/>.</summary>
/// <see cref="Detail"/> is the small gray picture that confirms a match (see <see cref="ImageHash.Detail"/>); without it the check is skipped.
internal sealed record ImageEntry(string Path, long Size, int Width, int Height, ulong[] Hashes, double Contrast = 255, byte[]? Detail = null)
{
    /// <summary>Too even to say what it shows (see <see cref="ImageHash.FlatContrast"/>): never a copy, never kept for one.</summary>
    public bool IsFlat => Contrast < ImageHash.FlatContrast;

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

    /// <summary>
    /// Smallest correlation of the <see cref="ImageHash.Detail"/> pictures for a copy. Measured on a real library: WhatsApp
    /// copies give 0.995-1.000, while different shots of the same scene taken seconds apart (often by someone else and
    /// sent through WhatsApp) and look-alike smooth pictures stay at or below 0.985.
    /// </summary>
    public const double MinCorrelation = 0.99;

    /// <summary>
    /// Largest difference between the shapes (long side / short side) of a copy and its keeper. Resizing keeps the shape,
    /// so a 4:3 photo is never a copy of a 16:9 one.
    /// </summary>
    public const double MaxShapeDifference = 0.03;

    /// <summary>Largest gap between two file numbers that still counts as one burst.</summary>
    private const int BurstNumberGap = 3;

    /// <summary>Largest gap between two shooting times written in the names (IMG_20230115_103559) that still counts as one burst.</summary>
    private static readonly TimeSpan BurstTimeGap = TimeSpan.FromSeconds(10);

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

    /// <summary>The orientation of <paramref name="b"/> (index into its hashes) closest to <paramref name="a"/> as shown, and its distance; the first one on a tie.</summary>
    public static (int Orientation, int Distance) BestOrientation(ImageEntry a, ImageEntry b)
    {
        (int orientation, int distance) best = (0, int.MaxValue);
        for (int k = 0; k < b.Hashes.Length; k++)
        {
            int d = Distance(a.Hash, b.Hashes[k]);
            if (d < best.distance)
            {
                best = (k, d);
            }
        }

        return best;
    }

    /// <summary>Same shape (long side / short side), whichever way each one is turned.</summary>
    public static bool SameShape(int widthA, int heightA, int widthB, int heightB)
    {
        if (Math.Min(widthA, heightA) <= 0 || Math.Min(widthB, heightB) <= 0)
        {
            return true; // unknown dimensions: nothing to compare
        }

        double a = (double)Math.Max(widthA, heightA) / Math.Min(widthA, heightA);
        double b = (double)Math.Max(widthB, heightB) / Math.Min(widthB, heightB);
        return Math.Abs(a / b - 1) <= MaxShapeDifference;
    }

    /// <summary>
    /// The finer gray pictures agree once <paramref name="b"/> is turned the way its hash matched (see <see cref="MinCorrelation"/>).
    /// True when either picture has no <see cref="ImageEntry.Detail"/>.
    /// </summary>
    public static bool LooksTheSame(ImageEntry a, ImageEntry b)
    {
        if (a.Detail is null || b.Detail is null)
        {
            return true;
        }

        byte[] turned = ImageHash.Orient(b.Detail, ImageHash.DetailSide, BestOrientation(a, b).Orientation);
        return ImageHash.Correlation(a.Detail, turned) >= MinCorrelation;
    }

    /// <summary>True when the smaller value is at least <paramref name="minDifference"/> below the larger one.</summary>
    public static bool DiffersBy(double a, double b, double minDifference)
    {
        double larger = Math.Max(a, b);
        return larger > 0 && Math.Min(a, b) <= larger * (1 - minDifference);
    }

    /// <summary>
    /// Two shots of one burst: same dimensions, and names that tell they were taken right after each other.
    /// <list type="bullet">
    /// <item>Names with the shooting time (IMG_20230115_103559, 20230115_103559, PXL_20230115_103559123): at most 10 seconds apart.
    /// Samsung marks several shots of the same second with "(1)", "(2)" right after the name (20230115_103512(1)).</item>
    /// <item>Other names: the same text followed by numbers 1 to 3 apart (IMG_0412 / IMG_0413).</item>
    /// </list>
    /// The same name twice, or with " (2)" after a space (a copy made by Windows or by this app), is the same photo, not a burst.
    /// </summary>
    public static bool IsBurst(ImageEntry a, ImageEntry b)
    {
        if (a.Width != b.Width || a.Height != b.Height)
        {
            return false;
        }

        (string nameA, string? counterA) = SplitSameSecondCounter(System.IO.Path.GetFileNameWithoutExtension(a.Path));
        (string nameB, string? counterB) = SplitSameSecondCounter(System.IO.Path.GetFileNameWithoutExtension(b.Path));

        if (ShotTime(nameA) is { } timeA && ShotTime(nameB) is { } timeB)
        {
            return string.Equals(nameA, nameB, StringComparison.OrdinalIgnoreCase)
                ? counterA != counterB
                : (timeA - timeB).Duration() <= BurstTimeGap;
        }

        Match first = TrailingNumber().Match(nameA);
        Match second = TrailingNumber().Match(nameB);
        if (!first.Success || !second.Success ||
            !string.Equals(first.Groups[1].Value, second.Groups[1].Value, StringComparison.OrdinalIgnoreCase) ||
            !long.TryParse(first.Groups[2].Value, out long x) || !long.TryParse(second.Groups[2].Value, out long y))
        {
            return false;
        }

        long gap = Math.Abs(x - y);
        return gap >= 1 && gap <= BurstNumberGap;
    }

    /// <summary>
    /// Splits Samsung's same-second marker off a name: "20230115_103512(1)" gives ("20230115_103512", "1"). A " (2)" after
    /// a space (a copy made by Windows or by this app) is just dropped, so the copy has the same name as its original.
    /// </summary>
    private static (string Name, string? Counter) SplitSameSecondCounter(string name)
    {
        name = CopySuffix().Replace(name, "");
        Match m = SameSecondCounter().Match(name);
        return m.Success ? (m.Groups[1].Value, m.Groups[2].Value) : (name, null);
    }

    /// <summary>The shooting time written in a name as yyyyMMdd_HHmmss (separator optional, milliseconds allowed after it).</summary>
    internal static DateTime? ShotTime(string name)
    {
        Match m = TimeInName().Match(name);
        if (!m.Success || !DateTime.TryParseExact(m.Groups[1].Value + m.Groups[2].Value, "yyyyMMddHHmmss",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out DateTime time))
        {
            return null;
        }

        string milliseconds = m.Groups[3].Value;
        return milliseconds.Length == 0 ? time : time.AddMilliseconds(int.Parse(milliseconds.PadRight(3, '0'), System.Globalization.CultureInfo.InvariantCulture));
    }

    public static bool IsCopy(ImageEntry a, ImageEntry b, int maxDistance = DefaultMaxDistance, double minDifference = DefaultMinDifference) =>
        !a.IsFlat && !b.IsFlat &&
        Distance(a, b) <= maxDistance &&
        SameShape(a.Width, a.Height, b.Width, b.Height) &&
        !IsBurst(a, b) &&
        (DiffersBy(a.LongestSide, b.LongestSide, minDifference) || DiffersBy(a.Size, b.Size, minDifference)) &&
        LooksTheSame(a, b);

    /// <summary>
    /// Walks the images from the best one (most pixels, then biggest file) down. Images in a reviewed folder
    /// (<see cref="IsInReviewedFolder"/>) are always kept and stay keepers, but one that is a lesser copy of another is still listed
    /// (it is moved only when ticked: see <see cref="SimilarCandidate.MoveReviewed"/>). An image that is a copy of
    /// an already kept one becomes its lesser copy (of the closest one, the first on a tie); any other image is kept.
    /// Every copy is compared directly with its keeper, so chains of "A looks like B, B looks like C" never pull in unrelated files.
    /// </summary>
    /// <remarks>
    /// Comparing every image with every one before it is the slow part, so it runs first, in parallel, and only
    /// remembers the few pairs that look alike. The walk then only looks at those pairs.
    /// </remarks>
    public static List<SimilarMatch> FindCopies(IEnumerable<ImageEntry> images, int maxDistance = DefaultMaxDistance,
        double minDifference = DefaultMinDifference, CancellationToken cancellationToken = default)
    {
        ImageEntry[] ordered = [.. images
            .OrderByDescending(i => i.Pixels)
            .ThenByDescending(i => i.Size)
            .ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase)];

        List<(int Index, int Distance)>?[] near = FindNearPairs(ordered, maxDistance, cancellationToken);

        var isKeeper = new bool[ordered.Length];
        List<SimilarMatch> matches = [];
        for (int i = 0; i < ordered.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ImageEntry image = ordered[i];

            SimilarMatch? best = null;
            // Earlier images first, so that a tie goes to the first keeper, as walking the keepers in order would.
            foreach ((int k, int distance) in near[i] ?? [])
            {
                if (isKeeper[k] && (best is null || distance < best.Distance) && IsCopy(ordered[k], image, maxDistance, minDifference))
                {
                    best = new SimilarMatch(ordered[k], image, distance);
                }
            }

            if (best is not null)
            {
                matches.Add(best);
            }

            // A reviewed file is listed as a copy but stays a keeper: its own copies are matched to it as before.
            isKeeper[i] = best is null || IsInReviewedFolder(image.Path);
        }

        return matches;
    }

    /// <summary>
    /// For each image, the earlier images (in ascending order) whose shown hash is within <paramref name="maxDistance"/>
    /// of any orientation of it, i.e. <see cref="Distance(ImageEntry, ImageEntry)"/> of (earlier, image). Null when there are none.
    /// </summary>
    internal static List<(int Index, int Distance)>?[] FindNearPairs(ImageEntry[] ordered, int maxDistance, CancellationToken cancellationToken)
    {
        // Flat arrays keep the inner loop tight: one xor and popcount per orientation.
        var shown = new ulong[ordered.Length];
        for (int i = 0; i < ordered.Length; i++)
        {
            shown[i] = ordered[i].Hash;
        }

        var near = new List<(int, int)>?[ordered.Length];
        var options = new ParallelOptions { CancellationToken = cancellationToken };
        Parallel.For(0, ordered.Length, options, i =>
        {
            ulong[] v = ordered[i].Hashes;
            ulong v0 = v[0], v1 = v[1], v2 = v[2], v3 = v[3], v4 = v[4], v5 = v[5], v6 = v[6], v7 = v[7];
            List<(int, int)>? found = null;
            for (int k = 0; k < i; k++)
            {
                ulong h = shown[k];
                int d = Math.Min(
                    Math.Min(Math.Min(BitOperations.PopCount(h ^ v0), BitOperations.PopCount(h ^ v1)),
                             Math.Min(BitOperations.PopCount(h ^ v2), BitOperations.PopCount(h ^ v3))),
                    Math.Min(Math.Min(BitOperations.PopCount(h ^ v4), BitOperations.PopCount(h ^ v5)),
                             Math.Min(BitOperations.PopCount(h ^ v6), BitOperations.PopCount(h ^ v7))));
                if (d <= maxDistance)
                {
                    (found ??= []).Add((k, d));
                }
            }

            near[i] = found;
        });

        return near;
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

    [GeneratedRegex(@" \(\d+\)$", RegexOptions.CultureInvariant)]
    private static partial Regex CopySuffix();

    [GeneratedRegex(@"^(.*\S)\((\d{1,3})\)$", RegexOptions.CultureInvariant)]
    private static partial Regex SameSecondCounter();

    [GeneratedRegex(@"(?<!\d)(\d{8})[_-]?(\d{6})(\d{0,3})(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex TimeInName();
}
