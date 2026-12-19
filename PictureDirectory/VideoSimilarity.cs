using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace PictureDirectory;

/// <summary>One video taken into account by the similarity search. <see cref="FrameHashes"/> is [frame][orientation].</summary>
internal sealed record VideoEntry(string Path, long Size, int Width, int Height, double Seconds, ulong[][] FrameHashes)
{
    public long Pixels => (long)Width * Height;

    public int LongestSide => Math.Max(Width, Height);
}

internal sealed record VideoMatch(VideoEntry Keeper, VideoEntry Copy, int Distance);

internal sealed record VideoSimilarOptions(
    string Root,
    bool MoveCopies,
    int MaxDistance = VideoSimilarity.DefaultMaxDistance,
    double MinDifference = SimilarityRules.DefaultMinDifference);

internal sealed record VideoSimilarSummary(int VideosScanned, int Unreadable, IReadOnlyList<VideoMatch> Matches, int Moved, int Failed);

/// <summary>
/// Finds videos that are a lesser version of another one (typically the WhatsApp copy of a camera video:
/// same length, same frames, smaller dimensions and file). Uses ffmpeg to take three small frames per video.
/// </summary>
internal static class VideoSimilarity
{
    /// <summary>Per frame; looser than for photos because video compression and scaling blur the frames more.</summary>
    public const int DefaultMaxDistance = 8;

    public const string CacheFileName = "_video-similarity-cache.tsv";
    public const string ReportFileName = "_similar-videos-report.csv";

    /// <summary>Extracts one <see cref="VideoFingerprint.FrameSide"/>-square gray frame at a time (in seconds). A seam so tests do not need ffmpeg.</summary>
    internal static Func<string, double, CancellationToken, Task<byte[]?>> FrameGrabber { get; set; } = GrabFrameAsync;

    /// <summary>Two copies are as long as each other, give or take what re-encoding and trimming a frame or two changes.</summary>
    public static bool SameLength(double a, double b) => Math.Abs(a - b) <= Math.Max(2, 0.05 * Math.Max(a, b));

    public static bool IsCopy(VideoEntry a, VideoEntry b, int maxDistance = DefaultMaxDistance, double minDifference = SimilarityRules.DefaultMinDifference) =>
        SameLength(a.Seconds, b.Seconds) &&
        VideoFingerprint.Distance(a.FrameHashes, b.FrameHashes) <= maxDistance &&
        (SimilarityRules.DiffersBy(a.LongestSide, b.LongestSide, minDifference) || SimilarityRules.DiffersBy(a.Size, b.Size, minDifference));

    /// <summary>Same greedy idea as <see cref="SimilarityRules.FindCopies"/>: the best video is kept, lesser copies are matched to it directly.</summary>
    public static List<VideoMatch> FindCopies(IEnumerable<VideoEntry> videos, int maxDistance = DefaultMaxDistance,
        double minDifference = SimilarityRules.DefaultMinDifference, CancellationToken cancellationToken = default)
    {
        List<VideoEntry> ordered = [.. videos
            .OrderByDescending(v => v.Pixels)
            .ThenByDescending(v => v.Size)
            .ThenBy(v => v.Path, StringComparer.OrdinalIgnoreCase)];

        List<VideoEntry> keepers = [];
        List<VideoMatch> matches = [];
        foreach (VideoEntry video in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();

            VideoMatch? best = null;
            foreach (VideoEntry keeper in keepers)
            {
                if (!IsCopy(keeper, video, maxDistance, minDifference))
                {
                    continue;
                }

                int distance = VideoFingerprint.Distance(keeper.FrameHashes, video.FrameHashes);
                if (best is null || distance < best.Distance)
                {
                    best = new VideoMatch(keeper, video, distance);
                }
            }

            if (best is null)
            {
                keepers.Add(video);
            }
            else
            {
                matches.Add(best);
            }
        }

        return matches;
    }

    public static async Task<VideoSimilarSummary> RunAsync(VideoSimilarOptions options, IProgress<string>? progress, CancellationToken token = default)
    {
        string root = System.IO.Path.GetFullPath(options.Root);
        List<string> files = [.. VideoCompressor.FindVideos(root, includeSubfolders: true).Where(f => !SimilarFinder.IsInSideFolder(root, f))];
        string cachePath = System.IO.Path.Combine(root, CacheFileName);
        Dictionary<string, CachedVideo> cache = LoadCache(cachePath);

        var entries = new System.Collections.Concurrent.ConcurrentBag<VideoEntry>();
        var fresh = new System.Collections.Concurrent.ConcurrentDictionary<string, CachedVideo>(StringComparer.OrdinalIgnoreCase);
        int done = 0;
        int unreadable = 0;

        await Parallel.ForEachAsync(files, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 3 }, async (path, ct) =>
        {
            var file = new FileInfo(path);
            CachedVideo? video = cache.TryGetValue(path, out CachedVideo? hit) && hit.Matches(file) ? hit : await ReadAsync(file, ct);
            if (video is null)
            {
                Interlocked.Increment(ref unreadable);
            }
            else
            {
                fresh[path] = video;
                entries.Add(new VideoEntry(path, file.Length, video.Width, video.Height, video.Seconds, video.FrameHashes));
            }

            progress?.Report($"Reading videos: {Interlocked.Increment(ref done)} of {files.Count}");
        });

        SaveCache(cachePath, cache, fresh);

        progress?.Report("Comparing videos...");
        List<VideoMatch> matches = FindCopies(entries, options.MaxDistance, options.MinDifference, token);

        int moved = 0;
        int failed = 0;
        if (options.MoveCopies)
        {
            foreach (VideoMatch match in matches)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    string destination = SimilarFinder.MoveToSimilarFolder(match.Copy.Path, System.IO.Path.Combine(root, SimilarFinder.SimilarFolder));
                    SimilarFinder.AppendLogRow(root, Row(match, destination));
                    moved++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed++;
                }
            }
        }

        return new VideoSimilarSummary(entries.Count, unreadable, matches, moved, failed);
    }

    /// <summary>Report of what was found, for the dry run (nothing is moved).</summary>
    public static string WriteReport(string root, IEnumerable<VideoMatch> matches)
    {
        string path = System.IO.Path.Combine(root, ReportFileName);
        var sb = new StringBuilder("\uFEFFkept;copy;distance;kept_size;copy_size;kept_dimensions;copy_dimensions\r\n");
        foreach (VideoMatch m in matches)
        {
            sb.AppendLine(Row(m, null));
        }

        File.WriteAllText(path, sb.ToString());
        return path;
    }

    private static string Row(VideoMatch m, string? destination) =>
        SimilarFinder.Row(m.Keeper.Path, m.Copy.Path, m.Distance, m.Keeper.Size, m.Copy.Size,
            m.Keeper.Width, m.Keeper.Height, m.Copy.Width, m.Copy.Height, destination);

    private static async Task<CachedVideo?> ReadAsync(FileInfo file, CancellationToken token)
    {
        VideoInfo info = await VideoCompressor.ProbeAsync(file.FullName, VideoCompressor.DefaultMbps, token);
        if (info.State == VideoState.Unreadable)
        {
            return null;
        }

        var frames = new List<ulong[]>();
        foreach (double position in VideoFingerprint.FramePositions)
        {
            byte[]? gray = await FrameGrabber(file.FullName, info.Seconds * position, token);
            if (gray is null || gray.Length != VideoFingerprint.FrameSide * VideoFingerprint.FrameSide)
            {
                return null;
            }

            frames.Add(VideoFingerprint.Hashes(gray));
        }

        return new CachedVideo(file.FullName, file.Length, file.LastWriteTimeUtc.Ticks, info.Width, info.Height, info.Seconds, [.. frames]);
    }

    private static async Task<byte[]?> GrabFrameAsync(string path, double seconds, CancellationToken token)
    {
        var start = new ProcessStartInfo("ffmpeg")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in new[]
        {
            "-v", "error", "-ss", seconds.ToString("0.###", CultureInfo.InvariantCulture), "-i", path, "-frames:v", "1",
            "-vf", $"scale={VideoFingerprint.FrameSide}:{VideoFingerprint.FrameSide}:flags=area,format=gray", "-f", "rawvideo", "-",
        })
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        try
        {
            var output = new MemoryStream();
            Task copy = process.StandardOutput.BaseStream.CopyToAsync(output, token);
            Task errors = process.StandardError.ReadToEndAsync(token);
            await Task.WhenAll(copy, errors);
            await process.WaitForExitAsync(token);
            return process.ExitCode == 0 ? output.ToArray() : null;
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            throw;
        }
    }

    private sealed record CachedVideo(string Path, long Size, long LastWriteTicks, int Width, int Height, double Seconds, ulong[][] FrameHashes)
    {
        public bool Matches(FileInfo file) => Size == file.Length && LastWriteTicks == file.LastWriteTimeUtc.Ticks;
    }

    private static Dictionary<string, CachedVideo> LoadCache(string path)
    {
        var result = new Dictionary<string, CachedVideo>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path))
        {
            return result;
        }

        try
        {
            foreach (string line in File.ReadLines(path))
            {
                string[] p = line.Split('\t');
                if (p.Length == 7 &&
                    long.TryParse(p[1], CultureInfo.InvariantCulture, out long size) &&
                    long.TryParse(p[2], CultureInfo.InvariantCulture, out long ticks) &&
                    int.TryParse(p[3], CultureInfo.InvariantCulture, out int width) &&
                    int.TryParse(p[4], CultureInfo.InvariantCulture, out int height) &&
                    double.TryParse(p[5], CultureInfo.InvariantCulture, out double seconds) &&
                    TryParseFrames(p[6], out ulong[][] frames))
                {
                    string key = p[0].TrimStart('\uFEFF');
                    result[key] = new CachedVideo(key, size, ticks, width, height, seconds, frames);
                }
            }
        }
        catch (IOException)
        {
            // A cache that cannot be read is just rebuilt.
        }

        return result;
    }

    private static bool TryParseFrames(string text, out ulong[][] frames)
    {
        string[] parts = text.Split('|');
        frames = new ulong[parts.Length][];
        for (int i = 0; i < parts.Length; i++)
        {
            string[] hashes = parts[i].Split(',');
            frames[i] = new ulong[hashes.Length];
            for (int k = 0; k < hashes.Length; k++)
            {
                if (!ulong.TryParse(hashes[k], CultureInfo.InvariantCulture, out frames[i][k]))
                {
                    return false;
                }
            }

            if (hashes.Length != VideoFingerprint.Orientations)
            {
                return false;
            }
        }

        return frames.Length == VideoFingerprint.FramePositions.Length;
    }

    private static void SaveCache(string path, Dictionary<string, CachedVideo> old, IReadOnlyDictionary<string, CachedVideo> fresh)
    {
        var merged = new Dictionary<string, CachedVideo>(old, StringComparer.OrdinalIgnoreCase);
        foreach ((string key, CachedVideo value) in fresh)
        {
            merged[key] = value;
        }

        try
        {
            File.WriteAllLines(path, merged.Values.Select(c => string.Join('\t', c.Path,
                c.Size.ToString(CultureInfo.InvariantCulture), c.LastWriteTicks.ToString(CultureInfo.InvariantCulture),
                c.Width.ToString(CultureInfo.InvariantCulture), c.Height.ToString(CultureInfo.InvariantCulture),
                c.Seconds.ToString("R", CultureInfo.InvariantCulture),
                string.Join('|', c.FrameHashes.Select(f => string.Join(',', f.Select(h => h.ToString(CultureInfo.InvariantCulture))))))));
        }
        catch (IOException)
        {
            // The cache is only a speed-up.
        }
    }
}
