using System.Globalization;
using System.Text;

namespace PictureDirectory;

internal sealed record SimilarOptions(
    string Root,
    bool MoveCopies,
    int MaxDistance = SimilarityRules.DefaultMaxDistance,
    double MinDifference = SimilarityRules.DefaultMinDifference);

/// <summary>A lesser copy (photo or video) and the file it is a copy of, as shown for review and written to the log.</summary>
internal sealed record SimilarCandidate(
    string KeeperPath, string CopyPath, int Distance, long KeeperSize, long CopySize,
    int KeeperWidth, int KeeperHeight, int CopyWidth, int CopyHeight, bool IsVideo)
{
    public static SimilarCandidate From(SimilarMatch m) => new(m.Keeper.Path, m.Copy.Path, m.Distance, m.Keeper.Size, m.Copy.Size,
        m.Keeper.Width, m.Keeper.Height, m.Copy.Width, m.Copy.Height, IsVideo: false);

    public static SimilarCandidate From(VideoMatch m) => new(m.Keeper.Path, m.Copy.Path, m.Distance, m.Keeper.Size, m.Copy.Size,
        m.Keeper.Width, m.Keeper.Height, m.Copy.Width, m.Copy.Height, IsVideo: true);
}

internal sealed record SimilarSummary(int ImagesScanned, int Unreadable, IReadOnlyList<SimilarMatch> Matches, int Moved, int Failed);

/// <summary>
/// Looks for lesser copies (resizes, WhatsApp versions) of the pictures under a folder and, when asked,
/// sets them aside in <see cref="SimilarFolder"/>. Nothing is ever deleted.
/// </summary>
internal static class SimilarFinder
{
    public const string SimilarFolder = "_similar";
    public const string LogFileName = "_similar-log.csv";
    public const string CacheFileName = "_similarity-cache.tsv";

    private static readonly string[] Extensions = [".jpg", ".jpeg", ".png"];

    public static SimilarSummary Run(SimilarOptions options, IProgress<string>? progress, CancellationToken cancellationToken = default)
    {
        string root = Path.GetFullPath(options.Root);
        List<FileInfo> files = [.. EnumerateImages(root)];
        Dictionary<string, CachedImage> cache = LoadCache(Path.Combine(root, CacheFileName));

        var entries = new System.Collections.Concurrent.ConcurrentBag<ImageEntry>();
        var fresh = new System.Collections.Concurrent.ConcurrentDictionary<string, CachedImage>(StringComparer.OrdinalIgnoreCase);
        int done = 0;
        int unreadable = 0;

        Parallel.ForEach(files, new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, file =>
        {
            CachedImage? cached = cache.TryGetValue(file.FullName, out CachedImage? hit) && hit.Matches(file) ? hit : null;
            if (cached is null)
            {
                (ulong[] Hashes, int Width, int Height)? computed = ImageHash.Compute(file.FullName);
                if (computed is { } c)
                {
                    cached = new CachedImage(file.FullName, file.Length, file.LastWriteTimeUtc.Ticks, c.Width, c.Height, c.Hashes);
                }
            }

            if (cached is null)
            {
                Interlocked.Increment(ref unreadable);
            }
            else
            {
                fresh[file.FullName] = cached;
                entries.Add(new ImageEntry(file.FullName, file.Length, cached.Width, cached.Height, cached.Hashes));
            }

            int n = Interlocked.Increment(ref done);
            if (n % 25 == 0)
            {
                progress?.Report($"Reading images: {n} of {files.Count}");
            }
        });

        SaveCache(Path.Combine(root, CacheFileName), cache, fresh);

        progress?.Report("Comparing images...");
        List<SimilarMatch> matches = SimilarityRules.FindCopies(entries, options.MaxDistance, options.MinDifference, cancellationToken);

        (int moved, int failed) = options.MoveCopies
            ? MoveCopies(root, matches.Select(SimilarCandidate.From), progress, cancellationToken)
            : (0, 0);

        return new SimilarSummary(entries.Count, unreadable, matches, moved, failed);
    }

    /// <summary>
    /// Moves each copy to <see cref="SimilarFolder"/> under <paramref name="root"/> and logs it. A copy that
    /// is gone or sits in a reviewed folder is left alone. Returns how many were moved and how many failed.
    /// </summary>
    public static (int Moved, int Failed) MoveCopies(string root, IEnumerable<SimilarCandidate> candidates,
        IProgress<string>? progress, CancellationToken cancellationToken = default)
    {
        int moved = 0;
        int failed = 0;
        foreach (SimilarCandidate c in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(c.CopyPath) || SimilarityRules.IsInReviewedFolder(c.CopyPath))
            {
                failed++;
                continue;
            }

            try
            {
                string destination = MoveToSimilarFolder(c.CopyPath, Path.Combine(root, SimilarFolder));
                AppendLogRow(root, Row(c, destination));
                moved++;
                progress?.Report($"Moved {moved}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed++;
            }
        }

        return (moved, failed);
    }

    /// <summary>Report of the matches that were found, for the dry run (nothing is moved).</summary>
    public static string WriteReport(string root, IEnumerable<SimilarMatch> matches)
    {
        string path = Path.Combine(root, "_similar-report.csv");
        var sb = new StringBuilder("\uFEFFkept;copy;distance;kept_size;copy_size;kept_dimensions;copy_dimensions\r\n");
        foreach (SimilarMatch m in matches)
        {
            sb.AppendLine(Row(m, null));
        }

        File.WriteAllText(path, sb.ToString());
        return path;
    }

    private static IEnumerable<FileInfo> EnumerateImages(string root)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.Offline,
        };

        foreach (FileInfo file in new DirectoryInfo(root).EnumerateFiles("*", options))
        {
            // Folders starting with "_" are the app's own (_duplicates, _review, _originals, _similar...).
            if (!IsInSideFolder(root, file.FullName) && Extensions.Contains(file.Extension.ToLowerInvariant()))
            {
                yield return file;
            }
        }
    }

    internal static string MoveToSimilarFolder(string filePath, string folder)
    {
        Directory.CreateDirectory(folder);
        string name = Path.GetFileNameWithoutExtension(filePath);
        string extension = Path.GetExtension(filePath);
        string destination = Path.Combine(folder, Path.GetFileName(filePath));
        for (int n = 2; File.Exists(destination); n++)
        {
            destination = Path.Combine(folder, $"{name} ({n}){extension}");
        }

        File.Move(filePath, destination);
        return destination;
    }

    internal static void AppendLogRow(string root, string row)
    {
        string log = Path.Combine(root, LogFileName);
        bool isNew = !File.Exists(log);
        using var writer = new StreamWriter(log, append: true, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        if (isNew)
        {
            writer.WriteLine("kept;copy;distance;kept_size;copy_size;kept_dimensions;copy_dimensions;moved_to");
        }

        writer.WriteLine(row);
    }

    /// <summary>True for files inside a folder whose name starts with "_" (the app's own side folders).</summary>
    internal static bool IsInSideFolder(string root, string filePath) =>
        Path.GetRelativePath(root, filePath).Split(Path.DirectorySeparatorChar).SkipLast(1).Any(part => part.StartsWith('_'));

    private static string Row(SimilarMatch m, string? destination) => Row(SimilarCandidate.From(m), destination);

    internal static string Row(SimilarCandidate c, string? destination) =>
        Row(c.KeeperPath, c.CopyPath, c.Distance, c.KeeperSize, c.CopySize,
            c.KeeperWidth, c.KeeperHeight, c.CopyWidth, c.CopyHeight, destination);

    internal static string Row(string keeper, string copy, int distance, long keeperSize, long copySize,
        int keeperWidth, int keeperHeight, int copyWidth, int copyHeight, string? destination)
    {
        string row = string.Join(';', Csv(keeper), Csv(copy), distance.ToString(CultureInfo.InvariantCulture),
            keeperSize.ToString(CultureInfo.InvariantCulture), copySize.ToString(CultureInfo.InvariantCulture),
            $"{keeperWidth}x{keeperHeight}", $"{copyWidth}x{copyHeight}");
        return destination is null ? row : $"{row};{Csv(destination)}";
    }

    internal static string Csv(string value) =>
        value.IndexOfAny([';', '"', '\n', '\r']) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;

    private sealed record CachedImage(string Path, long Size, long LastWriteTicks, int Width, int Height, ulong[] Hashes)
    {
        public bool Matches(FileInfo file) => Size == file.Length && LastWriteTicks == file.LastWriteTimeUtc.Ticks;
    }

    private static Dictionary<string, CachedImage> LoadCache(string path)
    {
        var result = new Dictionary<string, CachedImage>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path))
        {
            return result;
        }

        try
        {
            foreach (string line in File.ReadLines(path))
            {
                string[] p = line.Split('\t');
                if (p.Length == 6 && TryParseHashes(p[5], out ulong[] hashes) &&
                    long.TryParse(p[1], CultureInfo.InvariantCulture, out long size) &&
                    long.TryParse(p[2], CultureInfo.InvariantCulture, out long ticks) &&
                    int.TryParse(p[3], CultureInfo.InvariantCulture, out int width) &&
                    int.TryParse(p[4], CultureInfo.InvariantCulture, out int height))
                {
                    result[p[0].TrimStart('\uFEFF')] = new CachedImage(p[0].TrimStart('\uFEFF'), size, ticks, width, height, hashes);
                }
            }
        }
        catch (IOException)
        {
            // A cache that cannot be read is just rebuilt.
        }

        return result;
    }

    private static bool TryParseHashes(string text, out ulong[] hashes)
    {
        string[] parts = text.Split(',');
        hashes = new ulong[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!ulong.TryParse(parts[i], CultureInfo.InvariantCulture, out hashes[i]))
            {
                return false;
            }
        }

        return hashes.Length == 8;
    }

    private static void SaveCache(string path, Dictionary<string, CachedImage> old, IReadOnlyDictionary<string, CachedImage> fresh)
    {
        // Entries for files that were not seen this time (moved, or another run on a subfolder) are kept.
        var merged = new Dictionary<string, CachedImage>(old, StringComparer.OrdinalIgnoreCase);
        foreach ((string key, CachedImage value) in fresh)
        {
            merged[key] = value;
        }

        try
        {
            File.WriteAllLines(path, merged.Values.Select(c => string.Join('\t', c.Path,
                c.Size.ToString(CultureInfo.InvariantCulture), c.LastWriteTicks.ToString(CultureInfo.InvariantCulture),
                c.Width.ToString(CultureInfo.InvariantCulture), c.Height.ToString(CultureInfo.InvariantCulture),
                string.Join(',', c.Hashes.Select(h => h.ToString(CultureInfo.InvariantCulture))))));
        }
        catch (IOException)
        {
            // The cache is only a speed-up.
        }
    }
}
