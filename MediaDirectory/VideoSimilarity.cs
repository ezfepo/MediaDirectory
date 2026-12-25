using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace MediaDirectory;

/// <summary>
/// One video taken into account by the similarity search. <see cref="FrameHashes"/> is [frame][orientation];
/// <see cref="Contrast"/> is the highest of its frames' (see <see cref="ImageHash.Contrast"/>).
/// </summary>
internal sealed record VideoEntry(string Path, long Size, int Width, int Height, double Seconds, ulong[][] FrameHashes, double Contrast = 255)
{
    /// <summary>Every frame is too even to compare (a dark pocket clip): never a copy, never kept for one.</summary>
    public bool IsFlat => Contrast < ImageHash.FlatContrast;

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

    /// <summary>First line of the video cache; a cache written by another version is ignored and rebuilt.</summary>
    internal const string CacheHeader = "#mediadirectory-video-similarity v2";
    public const string ReportFileName = "_similar-videos-report.csv";

    /// <summary>Extracts one <see cref="VideoFingerprint.FrameSide"/>-square gray frame at a time (in seconds). A seam so tests do not need ffmpeg.</summary>
    internal static Func<string, double, CancellationToken, Task<byte[]?>> FrameGrabber { get; set; } = GrabFrameAsync;

    /// <summary>The same frame decoded by the graphics card, for <see cref="GpuFrames"/>; null when it cannot. A seam as well.</summary>
    internal static Func<string, double, CancellationToken, Task<byte[]?>> GpuFrameGrabber { get; set; } = GrabGpuFrameAsync;

    /// <summary>How often what was read is saved during a search, so a crash or a restart does not lose hours.</summary>
    internal static TimeSpan SaveEvery { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>Two copies are as long as each other, give or take what re-encoding and trimming a frame or two changes.</summary>
    public static bool SameLength(double a, double b) => Math.Abs(a - b) <= Math.Max(2, 0.05 * Math.Max(a, b));

    public static bool IsCopy(VideoEntry a, VideoEntry b, int maxDistance = DefaultMaxDistance, double minDifference = SimilarityRules.DefaultMinDifference) =>
        !a.IsFlat && !b.IsFlat &&
        SameLength(a.Seconds, b.Seconds) &&
        SimilarityRules.SameShape(a.Width, a.Height, b.Width, b.Height) &&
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

            if (best is not null)
            {
                matches.Add(best);
            }

            // A reviewed video is listed as a copy but stays a keeper.
            if (best is null || SimilarityRules.IsInReviewedFolder(video.Path))
            {
                keepers.Add(video);
            }
        }

        return matches;
    }

    /// <param name="scan">Optional: how many videos were read so far, for a progress bar.</param>
    public static async Task<VideoSimilarSummary> RunAsync(VideoSimilarOptions options, IProgress<string>? progress, CancellationToken token = default,
        IProgress<ScanProgress>? scan = null)
    {
        string root = System.IO.Path.GetFullPath(options.Root);
        List<string> files = [.. VideoCompressor.FindVideos(root, includeSubfolders: true).Where(f => !SimilarFinder.IsInSideFolder(root, f))];
        string cachePath = System.IO.Path.Combine(root, CacheFileName);
        Dictionary<string, CachedVideo> cache = LoadCache(cachePath);

        var entries = new System.Collections.Concurrent.ConcurrentBag<VideoEntry>();
        var fresh = new System.Collections.Concurrent.ConcurrentDictionary<string, CachedVideo>(StringComparer.OrdinalIgnoreCase);
        int done = 0;
        int unreadable = 0;
        int remembered = 0;
        var gpu = new GpuFrames();
        var saving = new Lock();
        var sinceSaved = Stopwatch.StartNew();
        scan?.Report(new ScanProgress(ScanStage.ReadingVideos, 0, files.Count));

        try
        {
            await Parallel.ForEachAsync(files, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 4 }, async (path, ct) =>
            {
                var file = new FileInfo(path);
                CachedVideo? video;
                try
                {
                    if (cache.TryGetValue(path, out CachedVideo? hit) && hit.Matches(file))
                    {
                        video = hit;
                        Interlocked.Increment(ref remembered);
                    }
                    else
                    {
                        video = await ReadAsync(file, gpu, ct);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    video = null; // gone or locked since the folder was listed
                }

                if (video is null)
                {
                    Interlocked.Increment(ref unreadable);
                }
                else
                {
                    fresh[path] = video;
                    entries.Add(new VideoEntry(path, file.Length, video.Width, video.Height, video.Seconds, video.FrameHashes, video.Contrast));
                }

                int n = Interlocked.Increment(ref done);
                progress?.Report($"Reading videos: {n} of {files.Count}");
                scan?.Report(new ScanProgress(ScanStage.ReadingVideos, n, files.Count, Volatile.Read(ref remembered)));

                if (saving.TryEnter())
                {
                    try
                    {
                        if (sinceSaved.Elapsed >= SaveEvery)
                        {
                            SaveCache(cachePath, cache, fresh);
                            sinceSaved.Restart();
                        }
                    }
                    finally
                    {
                        saving.Exit();
                    }
                }
            });
        }
        finally
        {
            // Also when cancelled: the videos already read do not have to be read again next time.
            SaveCache(cachePath, cache, fresh);
        }

        progress?.Report("Comparing videos...");
        scan?.Report(new ScanProgress(ScanStage.ComparingVideos, 0, 0));
        List<VideoMatch> matches = FindCopies(entries, options.MaxDistance, options.MinDifference, token);

        (int moved, int failed) = options.MoveCopies
            ? SimilarFinder.MoveCopies(root, matches.Select(SimilarCandidate.From).Where(c => !c.IsReviewedCopy), progress, token)
            : (0, 0);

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

    private static string Row(VideoMatch m, string? destination) => SimilarFinder.Row(SimilarCandidate.From(m), destination);

    private static async Task<CachedVideo?> ReadAsync(FileInfo file, GpuFrames gpu, CancellationToken token)
    {
        VideoInfo info = await VideoCompressor.ProbeAsync(file.FullName, VideoCompressor.DefaultMbps, token);
        if (info.State == VideoState.Unreadable)
        {
            return null;
        }

        var frames = new List<ulong[]>();
        double contrast = 0;
        foreach (double position in VideoFingerprint.FramePositions)
        {
            byte[]? gray = await gpu.GrabAsync(info, info.Seconds * position, token);
            if (gray is null || gray.Length != VideoFingerprint.FrameSide * VideoFingerprint.FrameSide)
            {
                return null;
            }

            frames.Add(VideoFingerprint.Hashes(gray));
            contrast = Math.Max(contrast, ImageHash.Contrast(gray));
        }

        return new CachedVideo(file.FullName, file.Length, file.LastWriteTimeUtc.Ticks, info.Width, info.Height, info.Seconds, contrast, [.. frames]);
    }

    private static Task<byte[]?> GrabFrameAsync(string path, double seconds, CancellationToken token) =>
        FfmpegOutput(FrameArguments(path, seconds, gpu: false), token);

    private static Task<byte[]?> GrabGpuFrameAsync(string path, double seconds, CancellationToken token) =>
        FfmpegOutput(FrameArguments(path, seconds, gpu: true), token);

    /// <summary>With the card, the decoded frames stay in its memory and only the wanted one is copied out (hwdownload).</summary>
    internal static List<string> FrameArguments(string path, double seconds, bool gpu)
    {
        string filter = $"scale={VideoFingerprint.FrameSide}:{VideoFingerprint.FrameSide}:flags=area,format=gray";
        string[] card = gpu ? ["-hwaccel", "d3d11va", "-hwaccel_output_format", "d3d11"] : [];
        return
        [
            "-v", "error", .. card, "-ss", seconds.ToString("0.###", CultureInfo.InvariantCulture), "-i", path, "-frames:v", "1",
            "-vf", gpu ? "hwdownload,format=nv12," + filter : filter, "-f", "rawvideo", "-",
        ];
    }

    /// <summary>
    /// A frame of the video (one second in, or the first one for shorter videos) whose longest side is at most
    /// <paramref name="maxSide"/>, for the review window. Null when ffmpeg cannot read it.
    /// </summary>
    public static async Task<Bitmap?> ThumbnailAsync(string path, int maxSide, CancellationToken token = default)
    {
        foreach (string seconds in new[] { "1", "0" })
        {
            byte[]? bytes;
            try
            {
                bytes = await FfmpegOutput(
                [
                    "-v", "error", "-ss", seconds, "-i", path, "-frames:v", "1",
                    "-vf", $"scale={maxSide}:{maxSide}:force_original_aspect_ratio=decrease",
                    "-f", "image2pipe", "-c:v", "bmp", "-",
                ], token).ConfigureAwait(false);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return null; // ffmpeg is not installed
            }

            if (bytes is { Length: > 0 })
            {
                try
                {
                    using var stream = new MemoryStream(bytes);
                    using Image decoded = Image.FromStream(stream);
                    return new Bitmap(decoded); // a copy that does not need the stream
                }
                catch (ArgumentException)
                {
                    return null;
                }
            }
        }

        return null;
    }

    /// <summary>Runs ffmpeg and returns what it wrote to its output, or null when it failed. A seam so tests do not need ffmpeg.</summary>
    internal static Func<IReadOnlyList<string>, CancellationToken, Task<byte[]?>> FfmpegOutput { get; set; } = RunFfmpegAsync;

    private static async Task<byte[]?> RunFfmpegAsync(IReadOnlyList<string> arguments, CancellationToken token)
    {
        var start = new ProcessStartInfo("ffmpeg")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in arguments)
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

    private sealed record CachedVideo(string Path, long Size, long LastWriteTicks, int Width, int Height, double Seconds, double Contrast, ulong[][] FrameHashes)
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
            using IEnumerator<string> lines = File.ReadLines(path).GetEnumerator();
            if (!lines.MoveNext() || lines.Current.TrimStart('\uFEFF') != CacheHeader)
            {
                return result; // written by an older version: read again
            }

            while (lines.MoveNext())
            {
                string[] p = lines.Current.Split('\t');
                if (p.Length == 8 &&
                    double.TryParse(p[6], CultureInfo.InvariantCulture, out double contrast) &&
                    long.TryParse(p[1], CultureInfo.InvariantCulture, out long size) &&
                    long.TryParse(p[2], CultureInfo.InvariantCulture, out long ticks) &&
                    int.TryParse(p[3], CultureInfo.InvariantCulture, out int width) &&
                    int.TryParse(p[4], CultureInfo.InvariantCulture, out int height) &&
                    double.TryParse(p[5], CultureInfo.InvariantCulture, out double seconds) &&
                    TryParseFrames(p[7], out ulong[][] frames))
                {
                    string key = p[0].TrimStart('\uFEFF');
                    result[key] = new CachedVideo(key, size, ticks, width, height, seconds, contrast, frames);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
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
        Dictionary<string, CachedVideo> merged = SimilarFinder.MergeCache(old, fresh);
        string temporary = path + ".tmp"; // swapped in whole: a stop halfway leaves the list as it was

        try
        {
            File.WriteAllLines(temporary, merged.Values.Select(c => string.Join('\t', c.Path,
                c.Size.ToString(CultureInfo.InvariantCulture), c.LastWriteTicks.ToString(CultureInfo.InvariantCulture),
                c.Width.ToString(CultureInfo.InvariantCulture), c.Height.ToString(CultureInfo.InvariantCulture),
                c.Seconds.ToString("R", CultureInfo.InvariantCulture), c.Contrast.ToString("0.##", CultureInfo.InvariantCulture),
                string.Join('|', c.FrameHashes.Select(f => string.Join(',', f.Select(h => h.ToString(CultureInfo.InvariantCulture)))))))
                .Prepend(CacheHeader));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The cache is only a speed-up.
            try
            {
                File.Delete(temporary);
            }
            catch (Exception again) when (again is IOException or UnauthorizedAccessException)
            {
                // Written over by the next save.
            }
        }
    }
}
