using System.Globalization;
using System.Text;

namespace MediaDirectory;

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
    /// <summary>"Move both" on the page: the kept file is moved as well, once its copies were.</summary>
    public bool MoveKeeper { get; init; }

    /// <summary>The kept file as a file to move: its log row names it as both kept file and copy.</summary>
    public SimilarCandidate Keeper => this with
    {
        CopyPath = KeeperPath, CopySize = KeeperSize, CopyWidth = KeeperWidth, CopyHeight = KeeperHeight, Distance = 0, MoveKeeper = false,
    };

    public static SimilarCandidate From(SimilarMatch m) => new(m.Keeper.Path, m.Copy.Path, m.Distance, m.Keeper.Size, m.Copy.Size,
        m.Keeper.Width, m.Keeper.Height, m.Copy.Width, m.Copy.Height, IsVideo: false);

    public static SimilarCandidate From(VideoMatch m) => new(m.Keeper.Path, m.Copy.Path, m.Distance, m.Keeper.Size, m.Copy.Size,
        m.Keeper.Width, m.Keeper.Height, m.Copy.Width, m.Copy.Height, IsVideo: true);
}

/// <summary>What a near-duplicate search is doing.</summary>
internal enum ScanStage { ReadingPictures, ComparingPictures, ReadingVideos, ComparingVideos }

/// <summary>
/// Progress of a near-duplicate search: <paramref name="Total"/> is 0 while the stage cannot be counted.
/// <paramref name="Remembered"/> of the done ones came from the cache at once.
/// </summary>
internal sealed record ScanProgress(ScanStage Stage, int Done, int Total, int Remembered = 0)
{
    /// <summary>Time left at the pace of the files really read: the remembered ones say nothing about the rest.</summary>
    public TimeSpan? Remaining(TimeSpan elapsed) => ProgressEstimate.Remaining(Done - Remembered, Total - Remembered, elapsed);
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

    /// <summary>What the pages say of a kept file that was moved too.</summary>
    public const string KeeperMovedReason = "kept file, moved with its copies";

    /// <summary>Whether a row of the move log is a kept file's own: it is the same file in both columns.</summary>
    public static bool IsKeeperRow(string[] row) => row[0].Equals(row[1], StringComparison.OrdinalIgnoreCase);

    public const string CacheFileName = "_similarity-cache.tsv";
    public const string ReportFileName = "_similar-report.csv";

    /// <summary>First line of the cache; a cache made by another version of the hash is ignored and rebuilt.</summary>
    internal static readonly string CacheHeader = $"#mediadirectory-similarity v{ImageHash.Version}";

    /// <summary>HEIC and WebP are read when their Windows codecs are installed; otherwise they count as unreadable.</summary>
    private static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".heic", ".webp"];

    public static SimilarSummary Run(SimilarOptions options, IProgress<string>? progress, CancellationToken cancellationToken = default) =>
        RunAsync(options, progress, cancellationToken).GetAwaiter().GetResult();

    /// <param name="scan">Optional: how many pictures were read so far, for a progress bar.</param>
    public static async Task<SimilarSummary> RunAsync(SimilarOptions options, IProgress<string>? progress, CancellationToken cancellationToken = default,
        IProgress<ScanProgress>? scan = null)
    {
        string root = Path.GetFullPath(options.Root);
        List<FileInfo> files = [.. EnumerateImages(root)];
        string cachePath = Path.Combine(root, CacheFileName);
        Dictionary<string, CachedImage> cache = LoadCache(cachePath);

        var entries = new System.Collections.Concurrent.ConcurrentBag<ImageEntry>();
        var fresh = new System.Collections.Concurrent.ConcurrentDictionary<string, CachedImage>(StringComparer.OrdinalIgnoreCase);
        int done = 0;
        int unreadable = 0;
        scan?.Report(new ScanProgress(ScanStage.ReadingPictures, 0, files.Count));

        try
        {
            var parallel = new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) };
            await Parallel.ForEachAsync(files, parallel, async (file, token) =>
            {
                CachedImage? cached = cache.TryGetValue(file.FullName, out CachedImage? hit) && hit.Matches(file) ? hit : null;
                if (cached is null)
                {
                    var computed = await ImageHash.ComputeAsync(file.FullName, token).ConfigureAwait(false);
                    if (computed is { } c)
                    {
                        cached = new CachedImage(file.FullName, file.Length, file.LastWriteTimeUtc.Ticks, c.Width, c.Height, c.Contrast, c.Hashes, c.Detail);
                    }
                }

                if (cached is null)
                {
                    Interlocked.Increment(ref unreadable);
                }
                else
                {
                    fresh[file.FullName] = cached;
                    entries.Add(new ImageEntry(file.FullName, file.Length, cached.Width, cached.Height, cached.Hashes, cached.Contrast, cached.Detail));
                }

                int n = Interlocked.Increment(ref done);
                if (n % 25 == 0)
                {
                    progress?.Report($"Reading images: {n} of {files.Count}");
                }

                if (n % 5 == 0 || n == files.Count)
                {
                    scan?.Report(new ScanProgress(ScanStage.ReadingPictures, n, files.Count));
                }
            }).ConfigureAwait(false);
        }
        finally
        {
            // Also when cancelled: the pictures already read do not have to be read again next time.
            SaveCache(cachePath, cache, fresh);
        }

        progress?.Report($"Comparing {entries.Count} images...");
        scan?.Report(new ScanProgress(ScanStage.ComparingPictures, 0, 0));
        List<SimilarMatch> matches = SimilarityRules.FindCopies(entries, options.MaxDistance, options.MinDifference, cancellationToken);

        (int moved, int failed) = options.MoveCopies
            ? MoveCopies(root, matches.Select(SimilarCandidate.From), progress, cancellationToken)
            : (0, 0);

        return new SimilarSummary(entries.Count, unreadable, matches, moved, failed);
    }

    /// <summary>
    /// Moves each copy to <see cref="SimilarFolder"/> under <paramref name="root"/> and logs it. A copy that
    /// is gone or sits in a reviewed folder is left alone, and so is a copy whose keeper is no longer there
    /// (otherwise the library would be left without any version of the picture). Returns how many were moved and how many failed;
    /// the moved ones are also added to <paramref name="movedFiles"/> when given. Kept files asked for
    /// (<see cref="SimilarCandidate.MoveKeeper"/>) go last, each only when all the copies that asked for it were moved.
    /// </summary>
    /// <remarks>
    /// The log is the only record of where each file came from, so it is opened right before the first move: when it cannot be
    /// written (open in Excel, for instance) nothing is moved and an <see cref="IOException"/> says why. If a row still cannot
    /// be written, that file is moved back and the run stops with the same exception.
    /// </remarks>
    /// <param name="openLog">Opens the move log for a root; tests pass a log that fails. Defaults to the real file.</param>
    public static (int Moved, int Failed) MoveCopies(string root, IEnumerable<SimilarCandidate> candidates,
        IProgress<string>? progress, CancellationToken cancellationToken = default, ICollection<SimilarCandidate>? movedFiles = null,
        Func<string, StreamWriter>? openLog = null)
    {
        List<SimilarCandidate> list = [.. candidates];
        if (list.Count == 0)
        {
            return (0, 0);
        }

        StreamWriter? log = null;
        int moved = 0;
        int failed = 0;
        try
        {
            HashSet<string> gone = new(StringComparer.OrdinalIgnoreCase);
            IEnumerable<SimilarCandidate> keepers = list.Where(c => c.MoveKeeper)
                .GroupBy(c => c.KeeperPath, StringComparer.OrdinalIgnoreCase)
                .Select(group => (group.First().Keeper, AllMoved: group.All(c => gone.Contains(c.CopyPath)))) // asked when its turn comes
                .Where(k =>
                {
                    failed += k.AllMoved ? 0 : 1;
                    return k.AllMoved;
                })
                .Select(k => k.Keeper);
            foreach (SimilarCandidate c in list.Concat(keepers))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!File.Exists(c.CopyPath) || !File.Exists(c.KeeperPath) || SimilarityRules.IsInReviewedFolder(c.CopyPath))
                {
                    failed++;
                    continue;
                }

                log ??= (openLog ?? OpenLog)(root);
                string destination;
                try
                {
                    destination = MoveToSimilarFolder(c.CopyPath, Path.Combine(root, SimilarFolder));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed++; // locked or no permission: it stays where it is
                    continue;
                }

                try
                {
                    log.WriteLine(Row(c, destination));
                    log.Flush();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Closed without writing what is left of the row: if the error passes, the log must not claim this move.
                    DiscardLog(log);
                    log = null;
                    try
                    {
                        File.Move(destination, c.CopyPath); // back where it was, so no move goes unrecorded
                    }
                    catch (Exception undo) when (undo is IOException or UnauthorizedAccessException)
                    {
                        throw new IOException($"Could not write {LogFileName}, and {c.CopyPath} could not be moved back: it is at {destination}.", ex);
                    }

                    throw new IOException($"Could not write {LogFileName}; {c.CopyPath} was left where it was.", ex);
                }

                moved++;
                gone.Add(c.CopyPath);
                movedFiles?.Add(c);
                progress?.Report($"Moved {moved}");
            }
        }
        finally
        {
            try
            {
                log?.Dispose(); // also when cancelled or stopped by an error
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // the row that failed is still buffered; every logged move was flushed already
            }
        }

        return (moved, failed);
    }

    /// <summary>Closes the log's file without flushing the writer, so a half-written row is dropped.</summary>
    private static void DiscardLog(StreamWriter log)
    {
        try
        {
            log.BaseStream.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Opens the move log for appending (writing its header when it is new).</summary>
    private static StreamWriter OpenLog(string root)
    {
        string path = Path.Combine(root, LogFileName);
        StreamWriter? writer = null;
        try
        {
            Directory.CreateDirectory(root);
            bool isNew = !File.Exists(path) || new FileInfo(path).Length == 0;
            // Unbuffered: a row that fails is not kept in memory to be written later, after its file was moved back.
            var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read, bufferSize: 1);
            // A buffer far longer than any row: each row reaches the file in one write, never half of it.
            writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: isNew), bufferSize: 65536);
            if (isNew)
            {
                writer.WriteLine("kept;copy;distance;kept_size;copy_size;kept_dimensions;copy_dimensions;moved_to");
                writer.Flush();
            }

            return writer;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (writer is not null)
            {
                DiscardLog(writer); // not left open until the garbage collector finds it
            }

            throw new IOException($"Nothing was moved: {LogFileName} cannot be written (is it open in another program?).", ex);
        }
    }

    /// <summary>Report of the matches that were found, for the dry run (nothing is moved).</summary>
    public static string WriteReport(string root, IEnumerable<SimilarMatch> matches)
    {
        string path = Path.Combine(root, ReportFileName);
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
        string row = string.Join(CsvField.Separator, CsvField.Of(keeper), CsvField.Of(copy), distance.ToString(CultureInfo.InvariantCulture),
            keeperSize.ToString(CultureInfo.InvariantCulture), copySize.ToString(CultureInfo.InvariantCulture),
            $"{keeperWidth}x{keeperHeight}", $"{copyWidth}x{copyHeight}");
        return destination is null ? row : $"{row}{CsvField.Separator}{CsvField.Of(destination)}";
    }

    private sealed record CachedImage(string Path, long Size, long LastWriteTicks, int Width, int Height, double Contrast, ulong[] Hashes, byte[] Detail)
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
            using IEnumerator<string> lines = File.ReadLines(path).GetEnumerator();
            if (!lines.MoveNext() || lines.Current.TrimStart('\uFEFF') != CacheHeader)
            {
                return result; // made by an older hash: computed again
            }

            while (lines.MoveNext())
            {
                string[] p = lines.Current.Split('\t');
                if (p.Length == 8 && TryParseHashes(p[6], out ulong[] hashes) && TryParseDetail(p[7], out byte[] detail) &&
                    double.TryParse(p[5], CultureInfo.InvariantCulture, out double contrast) &&
                    long.TryParse(p[1], CultureInfo.InvariantCulture, out long size) &&
                    long.TryParse(p[2], CultureInfo.InvariantCulture, out long ticks) &&
                    int.TryParse(p[3], CultureInfo.InvariantCulture, out int width) &&
                    int.TryParse(p[4], CultureInfo.InvariantCulture, out int height))
                {
                    result[p[0]] = new CachedImage(p[0], size, ticks, width, height, contrast, hashes, detail);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A cache that cannot be read is just rebuilt.
        }

        return result;
    }

    private static bool TryParseDetail(string text, out byte[] detail)
    {
        try
        {
            detail = Convert.FromBase64String(text);
            return detail.Length == ImageHash.DetailSide * ImageHash.DetailSide;
        }
        catch (FormatException)
        {
            detail = [];
            return false;
        }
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

    /// <summary>
    /// What was read this time, plus the old entries of files that were not read but are still there (unreadable
    /// this time, for instance). Entries of files that are gone (moved, renamed, deleted) are dropped, so the cache does not keep growing.
    /// </summary>
    internal static Dictionary<string, T> MergeCache<T>(IReadOnlyDictionary<string, T> old, IReadOnlyDictionary<string, T> fresh)
    {
        var merged = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        foreach ((string key, T value) in old)
        {
            if (!fresh.ContainsKey(key) && File.Exists(key))
            {
                merged[key] = value;
            }
        }

        foreach ((string key, T value) in fresh)
        {
            merged[key] = value;
        }

        return merged;
    }

    private static void SaveCache(string path, Dictionary<string, CachedImage> old, IReadOnlyDictionary<string, CachedImage> fresh)
    {
        Dictionary<string, CachedImage> merged = MergeCache(old, fresh);

        try
        {
            File.WriteAllLines(path, merged.Values.Select(c => string.Join('\t', c.Path,
                c.Size.ToString(CultureInfo.InvariantCulture), c.LastWriteTicks.ToString(CultureInfo.InvariantCulture),
                c.Width.ToString(CultureInfo.InvariantCulture), c.Height.ToString(CultureInfo.InvariantCulture),
                c.Contrast.ToString("0.##", CultureInfo.InvariantCulture),
                string.Join(',', c.Hashes.Select(h => h.ToString(CultureInfo.InvariantCulture))),
                Convert.ToBase64String(c.Detail)))
                .Prepend(CacheHeader));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The cache is only a speed-up.
        }
    }
}
