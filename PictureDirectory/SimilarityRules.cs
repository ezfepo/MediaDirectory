using System.Numerics;
using System.Text.RegularExpressions;

namespace PictureDirectory;

/// <summary>One image taken into account by the similarity search. <see cref="Contrast"/>: see <see cref="ImageHash.Contrast"/>.</summary>
internal sealed record ImageEntry(string Path, long Size, int Width, int Height, ulong[] Hashes, double Contrast = 255)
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
        !IsBurst(a, b) &&
        (DiffersBy(a.LongestSide, b.LongestSide, minDifference) || DiffersBy(a.Size, b.Size, minDifference));

    /// <summary>
    /// Walks the images from the best one (most pixels, then biggest file) down. Images in a reviewed folder
    /// (<see cref="IsInReviewedFolder"/>) are always kept. An image that is a copy of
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
            if (!IsInReviewedFolder(image.Path))
            {
                // Earlier images first, so that a tie goes to the first keeper, as walking the keepers in order would.
                foreach ((int k, int distance) in near[i] ?? [])
                {
                    if (isKeeper[k] && (best is null || distance < best.Distance) && IsCopy(ordered[k], image, maxDistance, minDifference))
                    {
                        best = new SimilarMatch(ordered[k], image, distance);
                    }
                }
            }

            if (best is null)
            {
                isKeeper[i] = true;
            }
            else
            {
                matches.Add(best);
            }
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
