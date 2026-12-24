using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MediaDirectory;

internal enum VideoState
{
    Candidate,
    AlreadySmall,
    Hdr,
    Unreadable,
    /// <summary>Not worth compressing, but not an MP4: it can be turned into one.</summary>
    Convert,
}

/// <summary>
/// What a scan found out about one video. <paramref name="Seconds"/> is the whole file's length, which the sound alone can
/// reach; <paramref name="PictureSeconds"/> is the picture's, and 0 (like <paramref name="Frames"/>) when the file does not say.
/// </summary>
internal sealed record VideoInfo(
    string Path,
    long Size,
    int Width,
    int Height,
    double Seconds,
    double NominalFps,
    double AverageFps,
    string AudioCodec,
    int TargetKbps,
    long EstimatedSize,
    VideoState State,
    string VideoCodec = "",
    double PictureSeconds = 0,
    long Frames = 0)
{
    public double Mbps => Seconds > 0 ? Size * 8 / Seconds / 1_000_000 : 0;

    public long EstimatedSaving => State == VideoState.Candidate ? Size - EstimatedSize : 0;

    /// <summary>
    /// Whether Compress would do something with it (compress or convert to MP4); the others ("already small", HDR,
    /// unreadable, done) cannot be checked in the list.
    /// </summary>
    public bool CanProcess => State is VideoState.Candidate or VideoState.Convert;
}

/// <summary>
/// Non-UI video re-encoding to H.265 with ffmpeg. The original is never deleted: it is moved to
/// <see cref="OriginalsFolder"/> under the scanned folder and the smaller copy takes its place,
/// keeping the file timestamps (date sorting depends on them).
/// </summary>
internal static class VideoCompressor
{
    public const string OriginalsFolder = "_originals";

    /// <summary>
    /// Size and SHA-256 of every original that was compressed, so importing the same original again
    /// is still reported as a duplicate after <see cref="OriginalsFolder"/> has been emptied.
    /// </summary>
    public const string CompressedListFileName = "_compressed-originals.tsv";

    public const double DefaultMbps = 6;

    private const string TempMarker = ".compressing";

    /// <summary>
    /// True for the compressor's own temporary output (<c>name.compressing.mp4</c>), being written or left behind:
    /// it is never a video of the person's, so sorting and the duplicate check leave it alone.
    /// </summary>
    public static bool IsTemporary(string path) =>
        System.IO.Path.GetFileNameWithoutExtension(path).EndsWith(TempMarker, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the file is a video this app knows (by its extension).</summary>
    public static bool IsVideo(string path) => Extensions.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant());

    private const int AudioKbps = 128;

    /// <summary>Free space that must be left over besides what a copy is expected to take.</summary>
    private const long SpareBytes = 500_000_000;

    /// <summary>A video is only worth re-encoding if it is expected to lose at least this share of its size.</summary>
    private const double MinimumSavingShare = 0.25;

    /// <summary>Runs ffprobe and returns its JSON. A seam so tests do not need the real tool.</summary>
    internal static Func<IReadOnlyList<string>, CancellationToken, Task<string>> ProbeOutput { get; set; } =
        (arguments, token) => ReadOutputAsync("ffprobe", arguments, token);

    /// <summary>Runs ffmpeg with the given arguments, reporting progress. A seam so tests do not need the real tool.</summary>
    internal static Func<List<string>, double, IProgress<double>?, CancellationToken, Task> EncoderRun { get; set; } = RunEncoderAsync;

    private static readonly string[] Extensions =
        [".mp4", ".mov", ".3gp", ".avi", ".mpg", ".mpeg", ".mkv", ".wmv", ".m4v", ".mts", ".m2ts"];

    /// <summary>Extensions that can hold the H.265 output; anything else becomes .mp4.</summary>
    private static readonly string[] KeptExtensions = [".mp4", ".mov", ".m4v", ".mkv"];

    /// <summary>Containers that already are MP4, so there is nothing to convert.</summary>
    private static readonly string[] Mp4Extensions = [".mp4", ".m4v"];

    /// <summary>Video codecs that play fine inside an MP4 as they are, so converting does not re-encode them.</summary>
    private static readonly string[] CopiedCodecs = ["h264", "hevc"];

    /// <summary>Target video bitrate. <paramref name="mbps1080"/> is for 1080p; other sizes scale from it.</summary>
    public static int TargetKbps(int width, int height, double averageFps, double mbps1080)
    {
        int shortSide = Math.Min(width, height);
        double factor = shortSide switch
        {
            >= 2000 => 16.0 / 6,
            >= 1300 => 10.0 / 6,
            >= 900 => 1,
            >= 650 => 0.5,
            _ => 0.3,
        };

        // Real high frame rate (slow motion) needs more bits for the same quality.
        if (averageFps >= 50)
        {
            factor *= 1.5;
        }

        return (int)(mbps1080 * 1000 * factor);
    }

    /// <summary>
    /// Free space needed to compress a batch: every copy stays on disk next to its original (which is
    /// only moved), plus room for the largest copy to turn out twice its estimate, plus a spare.
    /// </summary>
    public static long RequiredSpace(IReadOnlyCollection<VideoInfo> videos) =>
        videos.Count == 0 ? 0 : videos.Sum(v => v.EstimatedSize) + videos.Max(v => v.EstimatedSize) + SpareBytes;

    /// <summary>
    /// The original that a compressed video replaced, looked for in the <see cref="OriginalsFolder"/> of
    /// every folder above it (the folder that was scanned is one of them). Null if there is none.
    /// </summary>
    public static string? FindOriginal(string path)
    {
        string name = System.IO.Path.GetFileNameWithoutExtension(path);
        for (var folder = new FileInfo(path).Directory; folder is not null; folder = folder.Parent)
        {
            string originals = System.IO.Path.Combine(folder.FullName, OriginalsFolder,
                System.IO.Path.GetRelativePath(folder.FullName, System.IO.Path.GetDirectoryName(path)!));
            if (!Directory.Exists(originals))
            {
                continue;
            }

            string same = System.IO.Path.Combine(originals, System.IO.Path.GetFileName(path));
            if (File.Exists(same))
            {
                return same;
            }

            // .avi, .mpg and .3gp originals were replaced by an .mp4.
            if (Directory.EnumerateFiles(originals, name + ".*")
                    .FirstOrDefault(f => System.IO.Path.GetFileNameWithoutExtension(f) == name) is { } other)
            {
                return other;
            }
        }

        return null;
    }

    public static bool IsToolAvailable()
    {
        try
        {
            return Run("ffmpeg", ["-version"]) == 0 && Run("ffprobe", ["-version"]) == 0;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    public static IEnumerable<string> FindVideos(string root, bool includeSubfolders)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = includeSubfolders, IgnoreInaccessible = true };
        string originals = $"{System.IO.Path.DirectorySeparatorChar}{OriginalsFolder}{System.IO.Path.DirectorySeparatorChar}";

        return Directory.EnumerateFiles(root, "*", options).Where(f =>
            Extensions.Contains(System.IO.Path.GetExtension(f).ToLowerInvariant()) &&
            !f.Contains(originals, StringComparison.OrdinalIgnoreCase) &&
            !IsTemporary(f));
    }

    public static async Task<List<VideoInfo>> ScanAsync(
        string root, bool includeSubfolders, double mbps1080, IProgress<string>? progress, CancellationToken token,
        IProgress<(int Done, int Total)>? counts = null)
    {
        string[] files = FindVideos(root, includeSubfolders).ToArray();
        var results = new VideoInfo[files.Length];
        int done = 0;
        counts?.Report((0, files.Length));

        await Parallel.ForEachAsync(
            Enumerable.Range(0, files.Length),
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token },
            async (i, ct) =>
            {
                results[i] = await ProbeAsync(files[i], mbps1080, ct);
                int count = Interlocked.Increment(ref done);
                progress?.Report($"Reading {count} of {files.Length}: {System.IO.Path.GetFileName(files[i])}");
                counts?.Report((count, files.Length));
            });

        return [.. results];
    }

    public static async Task<VideoInfo> ProbeAsync(string path, double mbps1080, CancellationToken token)
    {
        long size = new FileInfo(path).Length;

        string json = await ProbeOutput(
            ["-v", "error", "-show_entries",
             "stream=codec_type,codec_name,width,height,pix_fmt,r_frame_rate,avg_frame_rate,color_transfer,duration,nb_frames" +
             ":stream_tags=DURATION:format=duration",
             "-of", "json", path],
            token);

        return ParseProbe(json, path, size, mbps1080);
    }

    /// <summary>Turns the JSON that ffprobe printed into what is known about the video.</summary>
    internal static VideoInfo ParseProbe(string json, string path, long size, double mbps1080)
    {
        var unreadable = new VideoInfo(path, size, 0, 0, 0, 0, 0, "", 0, size, VideoState.Unreadable);

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement[] streams = document.RootElement.GetProperty("streams").EnumerateArray().ToArray();
            JsonElement? video = streams.Cast<JsonElement?>().FirstOrDefault(s => Text(s!.Value, "codec_type") == "video");
            string audio = streams.Where(s => Text(s, "codec_type") == "audio").Select(s => Text(s, "codec_name")).FirstOrDefault() ?? "";

            if (video is not { } v ||
                !double.TryParse(Text(document.RootElement.GetProperty("format"), "duration"), CultureInfo.InvariantCulture, out double seconds) ||
                seconds <= 0)
            {
                return unreadable;
            }

            int width = v.GetProperty("width").GetInt32();
            int height = v.GetProperty("height").GetInt32();
            double nominal = Rate(Text(v, "r_frame_rate"));
            double average = Rate(Text(v, "avg_frame_rate"));
            int target = TargetKbps(width, height, average, mbps1080);
            long estimated = (long)((target + AudioKbps) * 1000.0 / 8 * seconds);

            bool hdr = Text(v, "color_transfer") is "smpte2084" or "arib-std-b67" || Text(v, "pix_fmt").Contains("10");
            VideoState state = hdr ? VideoState.Hdr
                : estimated <= size * (1 - MinimumSavingShare) ? VideoState.Candidate
                : !Mp4Extensions.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant()) && FindOriginal(path) is null
                    ? VideoState.Convert
                : VideoState.AlreadySmall;

            return new VideoInfo(path, size, width, height, seconds, nominal, average, audio, target,
                state == VideoState.Candidate ? estimated : size, state, Text(v, "codec_name"),
                PictureLength(v), long.TryParse(Text(v, "nb_frames"), CultureInfo.InvariantCulture, out long frames) ? frames : 0);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return unreadable;
        }
    }

    /// <summary>Picks the Intel hardware encoder when it works, the (much slower) software one otherwise.</summary>
    public static string PickEncoder() =>
        Run("ffmpeg", ["-v", "quiet", "-f", "lavfi", "-i", "color=size=640x480:duration=0.2", "-pix_fmt", "nv12", "-c:v", "hevc_qsv", "-f", "null", "-"]) == 0
            ? "hevc_qsv"
            : "libx265";

    /// <summary>
    /// Re-encodes one video (or, in the <see cref="VideoState.Convert"/> state, turns it into an MP4) and swaps it in. Returns the path of the new file and its size.
    /// Throws, leaving the original where it was, if the result does not check out.
    /// </summary>
    public static async Task<(string Path, long Size)> CompressAsync(
        VideoInfo video, string root, string listRoot, string encoder, bool fast, IProgress<double>? progress, CancellationToken token)
    {
        string source = video.Path;
        string folder = System.IO.Path.GetDirectoryName(source)!;
        string name = System.IO.Path.GetFileNameWithoutExtension(source);
        string extension = System.IO.Path.GetExtension(source);
        bool convert = video.State == VideoState.Convert;
        bool keepExtension = !convert && KeptExtensions.Contains(extension.ToLowerInvariant());
        string finalPath = keepExtension ? source : System.IO.Path.Combine(folder, name + ".mp4");

        if (!keepExtension && File.Exists(finalPath))
        {
            throw new IOException($"{System.IO.Path.GetFileName(finalPath)} already exists");
        }

        var drive = new DriveInfo(System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(source))!);
        if (drive.AvailableFreeSpace < RequiredSpace([video]))
        {
            throw new IOException("not enough free disk space");
        }

        DateTime created = File.GetCreationTimeUtc(source);
        DateTime written = File.GetLastWriteTimeUtc(source);
        DateTime accessed = File.GetLastAccessTimeUtc(source);
        string tempPath = System.IO.Path.Combine(folder, name + TempMarker + System.IO.Path.GetExtension(finalPath));

        try
        {
            async Task Encode(int kbps)
            {
                try
                {
                    await EncodeAsync(video, tempPath, encoder, fast, kbps, progress, token);
                }
                catch (InvalidDataException)
                {
                    // The hardware encoder sometimes fails for no reason of the file's (e.g. around standby).
                    await Task.Delay(3000, token);
                    await EncodeAsync(video, tempPath, encoder, fast, kbps, progress, token);
                }
            }

            if (convert)
            {
                await ConvertAsync(video, tempPath, fast, progress, token);
            }
            else
            {
                await Encode(video.TargetKbps);
            }

            // Some phone videos declare a frame rate far above the real one (120 for a 30 fps clip), and the
            // encoder may then spend only a fraction of the target on them. That shows in the size of the copy,
            // so only then encode again asking for proportionally more.
            double declaredRatio = video.AverageFps > 0 ? video.NominalFps / video.AverageFps : 1;
            long firstSize = new FileInfo(tempPath).Length;
            if (!convert && declaredRatio > 1.2 && firstSize > 0 && firstSize < video.EstimatedSize / 2)
            {
                await Encode((int)(video.TargetKbps * Math.Min(declaredRatio, (double)video.EstimatedSize / firstSize)));
            }

            VideoInfo result = await ProbeAsync(tempPath, DefaultMbps, token);
            if (result.State == VideoState.Unreadable ||
                Math.Abs(result.Seconds - video.Seconds) > Math.Max(1, video.Seconds * 0.005) ||
                (video.AudioCodec.Length > 0 && result.AudioCodec.Length == 0))
            {
                throw new InvalidDataException("the compressed copy does not match the original (duration or audio)");
            }

            if (!KeepsPicture(video, result))
            {
                throw new InvalidDataException("the compressed copy is missing part of the picture");
            }

            if (!convert && result.Size >= video.Size)
            {
                throw new InvalidDataException("the compressed copy is not smaller");
            }

            await CheckNoHolesAsync(video, tempPath, token);

            File.SetCreationTimeUtc(tempPath, created);
            File.SetLastWriteTimeUtc(tempPath, written);
            File.SetLastAccessTimeUtc(tempPath, accessed);

            string hash = HashCache.ComputeHash(source);
            string backup = System.IO.Path.Combine(root, OriginalsFolder, System.IO.Path.GetRelativePath(root, source));
            if (File.Exists(backup))
            {
                throw new IOException($"{OriginalsFolder} already holds an original with this name");
            }

            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(backup)!);
            File.Move(source, backup); // never overwrites: an existing backup makes this fail

            // Recorded once the original is set aside, never before: a crash in between leaves an original that is not
            // recorded (a duplicate missed later), never a record whose original stayed in the folder (which would send
            // that only copy to _duplicates). If the list cannot be written, the original goes back and nothing changed.
            string list = System.IO.Path.Combine(listRoot, CompressedListFileName);
            string record = $"{video.Size}\t{hash}\t{source}";
            try
            {
                File.AppendAllText(list, record + Environment.NewLine, Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                PutBack(backup, source, ex);
                throw;
            }

            try
            {
                File.Move(tempPath, finalPath);
            }
            catch (Exception ex)
            {
                PutBack(backup, source, ex); // when it cannot, the original is in the originals folder and its record stays true
                if (!RecordRemover(list, record))
                {
                    throw new IOException(
                        $"{RecordLeftMarker}: the line ending in {source} must be deleted from {list} by hand, or a later sort " +
                        "may take a copy of this video for a duplicate", ex);
                }

                throw;
            }

            return (finalPath, result.Size);
        }
        finally
        {
            await DeleteTemporaryAsync(tempPath); // our own partial or rejected output
        }
    }

    /// <summary>
    /// Whether the copy's picture is as long as the original's. ffmpeg can end without an error having written a few seconds of
    /// picture under the whole sound, so the file's length proves nothing. An original that does not say how long its picture
    /// is must be matched in full, and a copy that does not say it is not accepted. What is missing before the end is
    /// found by <see cref="CheckNoHolesAsync"/>.
    /// </summary>
    internal static bool KeepsPicture(VideoInfo original, VideoInfo copy)
    {
        double expected = original.PictureSeconds > 0 ? original.PictureSeconds : original.Seconds;
        return copy.PictureSeconds > 0 && copy.PictureSeconds >= expected - Math.Max(1, expected * 0.005);
    }

    /// <summary>
    /// Compares when every picture and piece of sound is shown in both files, which finds a hole of a second or more anywhere:
    /// the lengths compared before allow for more the longer the video is. It reads both files whole, so it comes last.
    /// </summary>
    private static async Task CheckNoHolesAsync(VideoInfo video, string copyPath, CancellationToken token)
    {
        StreamTimes original = StreamTimes.Parse(await ProbeOutput(StreamTimes.Arguments(video.Path), token));
        StreamTimes copy = StreamTimes.Parse(await ProbeOutput(StreamTimes.Arguments(copyPath), token));
        if (StreamTimes.Missing(original, copy, countFrames: video.Frames > 0) is { } missing)
        {
            throw new InvalidDataException($"the compressed copy is missing part of the {missing}");
        }
    }

    /// <summary>Moves the original back from the originals folder, or says where it is when it cannot.</summary>
    private static void PutBack(string backup, string source, Exception cause)
    {
        try
        {
            File.Move(backup, source);
        }
        catch (Exception undo) when (undo is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"the original could not be put back and is now at {backup}", cause);
        }
    }

    /// <summary>
    /// Takes <paramref name="record"/> (every copy of it) out of the compressed-originals list, after a compression that did
    /// not happen; tried a few times while the list is locked. False when it is still there: the caller then says which
    /// line to delete (the duplicate check never matches a file against the record of its own path, but a moved copy would).
    /// </summary>
    internal static bool ForgetCompressed(string list, string record)
    {
        for (int attempt = 1; attempt <= 5; attempt++)
        {
            try
            {
                RemoveRecord(list, record);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(200);
            }
        }

        return false;
    }

    /// <summary>Starts the message of a compression whose original is back but whose record could not be taken out.</summary>
    internal const string RecordLeftMarker = "not compressed, but its record could not be taken out";

    /// <summary><see cref="ForgetCompressed"/>, swapped by tests to fail.</summary>
    internal static Func<string, string, bool> RecordRemover { get; set; } = ForgetCompressed;

    private static void RemoveRecord(string list, string record)
    {
        if (!File.Exists(list))
        {
            return;
        }

        // Every identical line goes, also one left by an earlier attempt that could not take it out. At worst that drops a
        // true record of the same original, which only means a duplicate is missed later, never a false one.
        List<string> lines = [.. File.ReadAllLines(list, Encoding.UTF8)];
        if (lines.RemoveAll(l => l.TrimStart('\uFEFF') == record) == 0)
        {
            return;
        }

        string temporary = list + ".tmp";
        File.WriteAllLines(temporary, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(temporary, list, overwrite: true);
    }

    /// <summary>
    /// Deletes a temporary copy, waiting a little for a just-killed ffmpeg to let go of it (the process
    /// on the PATH can be a launcher whose child takes a moment longer to exit). A file that stays
    /// locked is left behind; scans ignore it.
    /// </summary>
    private static async Task DeleteTemporaryAsync(string path)
    {
        for (int attempt = 1; attempt <= 20 && File.Exists(path); attempt++)
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
                await Task.Delay(250);
            }
        }
    }

    private static async Task EncodeAsync(
        VideoInfo video, string output, string encoder, bool fast, int kbps, IProgress<double>? progress, CancellationToken token)
    {
        await EncoderRun(EncodeArguments(video, output, encoder, fast, kbps), video.Seconds, progress, token);
    }

    internal static List<string> EncodeArguments(VideoInfo video, string output, string encoder, bool fast, int kbps)
    {
        List<string> arguments =
        [
            "-hide_banner", "-v", "error", "-nostats", "-progress", "pipe:1", "-y", "-i", video.Path,
            "-map", "0:v:0", "-map", "0:a?", "-map_metadata", "0",
            "-vf", "scale=trunc(iw/2)*2:trunc(ih/2)*2",
            "-c:v", encoder, "-preset", fast ? "veryfast" : encoder == "hevc_qsv" ? "slow" : "medium",
            "-b:v", $"{kbps}k", "-maxrate", $"{kbps * 5 / 3}k", "-bufsize", $"{kbps * 2}k",
            "-pix_fmt", encoder == "hevc_qsv" ? "nv12" : "yuv420p",
            "-fps_mode", "passthrough", // every frame keeps its own time, also in variable-rate videos
        ];

        arguments.AddRange(AudioArguments(video));

        if (!output.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase))
        {
            arguments.AddRange(["-tag:v", "hvc1", "-movflags", MovFlags(video)]);
        }

        arguments.Add(output);
        return arguments;
    }

    /// <summary>
    /// Writes an MP4 copy of the video. H.264 and H.265 pictures are copied untouched; older codecs are
    /// re-encoded to H.264, which plays everywhere, at a quality that looks like the original.
    /// </summary>
    private static Task ConvertAsync(
        VideoInfo video, string output, bool fast, IProgress<double>? progress, CancellationToken token) =>
        EncoderRun(ConvertArguments(video, output, fast), video.Seconds, progress, token);

    internal static List<string> ConvertArguments(VideoInfo video, string output, bool fast)
    {
        List<string> arguments =
        [
            "-hide_banner", "-v", "error", "-nostats", "-progress", "pipe:1", "-y", "-i", video.Path,
            "-map", "0:v:0", "-map", "0:a?", "-map_metadata", "0",
        ];

        // AVI has no frame timestamps of its own to copy, so it is always re-encoded.
        if (CopiedCodecs.Contains(video.VideoCodec) && !video.Path.EndsWith(".avi", StringComparison.OrdinalIgnoreCase))
        {
            arguments.AddRange(["-c:v", "copy"]);
            if (video.VideoCodec == "hevc")
            {
                arguments.AddRange(["-tag:v", "hvc1"]);
            }
        }
        else
        {
            arguments.AddRange(
            [
                "-vf", "bwdif=mode=send_frame:deint=interlaced,scale=trunc(iw/2)*2:trunc(ih/2)*2",
                "-c:v", "libx264", "-preset", fast ? "veryfast" : "slow", "-crf", "22",
                "-pix_fmt", "yuv420p", "-fps_mode", "passthrough",
            ]);
        }

        arguments.AddRange(video.AudioCodec == "ac3" ? ["-c:a", "copy"] : AudioArguments(video));
        arguments.AddRange(["-movflags", MovFlags(video), output]);
        return arguments;
    }

    /// <summary>
    /// .mov files (iPhone) keep where and on what they were recorded in QuickTime keys, which are only written
    /// with use_metadata_tags. Other sources must not get it: it would move their location out of the standard place.
    /// </summary>
    private static string MovFlags(VideoInfo video) =>
        video.Path.EndsWith(".mov", StringComparison.OrdinalIgnoreCase) ? "+faststart+use_metadata_tags" : "+faststart";

    private static string[] AudioArguments(VideoInfo video) => video.AudioCodec is "aac" or "mp3"
        ? ["-c:a", "copy"]
        : ["-c:a", "aac", "-b:a", $"{AudioKbps}k"];

    private static async Task RunEncoderAsync(
        List<string> arguments, double seconds, IProgress<double>? progress, CancellationToken token)
    {
        using Process process = Start("ffmpeg", arguments);
        try
        {
            Task<string> errors = process.StandardError.ReadToEndAsync(token);
            while (await process.StandardOutput.ReadLineAsync(token) is { } line)
            {
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                    long.TryParse(line["out_time_us=".Length..], out long microseconds))
                {
                    progress?.Report(Math.Clamp(microseconds / 1_000_000.0 / seconds, 0, 1));
                }
            }

            await process.WaitForExitAsync(token);
            if (process.ExitCode != 0)
            {
                string message = (await errors).Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "unknown error";
                throw new InvalidDataException($"ffmpeg failed: {message}");
            }
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            throw;
        }
    }

    private static Process Start(string tool, IEnumerable<string> arguments)
    {
        var info = new ProcessStartInfo(tool)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        return Process.Start(info)!;
    }

    private static int Run(string tool, IEnumerable<string> arguments)
    {
        using Process process = Start(tool, arguments);
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> errors = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        Task.WaitAll(output, errors);
        return process.ExitCode;
    }

    private static async Task<string> ReadOutputAsync(string tool, IEnumerable<string> arguments, CancellationToken token)
    {
        using Process process = Start(tool, arguments);
        try
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync(token);
            Task<string> errors = process.StandardError.ReadToEndAsync(token);
            await Task.WhenAll(output, errors);
            await process.WaitForExitAsync(token);
            return await output;
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(); // otherwise it still holds the file open
            throw;
        }
    }

    private static string Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) ? value.GetString() ?? "" : "";

    /// <summary>How long the picture is: MP4 and most others say it per stream, MKV in a tag ("00:01:02.500000000").</summary>
    private static double PictureLength(JsonElement stream)
    {
        if (double.TryParse(Text(stream, "duration"), CultureInfo.InvariantCulture, out double seconds))
        {
            return seconds;
        }

        string[] parts = stream.TryGetProperty("tags", out JsonElement tags) ? Text(tags, "DURATION").Split(':') : [];
        return parts.Length == 3 &&
               int.TryParse(parts[0], CultureInfo.InvariantCulture, out int hours) &&
               int.TryParse(parts[1], CultureInfo.InvariantCulture, out int minutes) &&
               double.TryParse(parts[2], CultureInfo.InvariantCulture, out double rest)
            ? hours * 3600 + minutes * 60 + rest
            : 0;
    }

    private static double Rate(string fraction)
    {
        string[] parts = fraction.Split('/');
        return parts.Length == 2 &&
               double.TryParse(parts[0], CultureInfo.InvariantCulture, out double top) &&
               double.TryParse(parts[1], CultureInfo.InvariantCulture, out double bottom) && bottom > 0
            ? top / bottom
            : 0;
    }
}
