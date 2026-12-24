using System.Globalization;
using System.Text;

namespace MediaDirectory;

/// <summary>
/// A video that was not done, with a reason a person can act on and the technical detail. Almost always it was left as it was;
/// when <see cref="OriginalMoved"/> is true its original is in <see cref="VideoCompressor.OriginalsFolder"/> instead.
/// </summary>
internal sealed record CompressFailure(VideoInfo Video, string Reason, string Detail)
{
    /// <summary>The original went to the originals folder and could not be put back: the folder no longer has it.</summary>
    public bool OriginalMoved => Reason == CompressionRun.OriginalMovedReason;
}

/// <summary>A video that was compressed or converted: where the new file is and its size.</summary>
internal sealed record CompressedVideo(VideoInfo Video, string NewPath, long NewSize);

/// <summary>
/// Progress of a compression run. <paramref name="Share"/> is the part of the total length done (0 to 1);
/// <paramref name="Finished"/> or <paramref name="Failed"/> is set once, when a video ends.
/// </summary>
internal sealed record CompressProgress(
    int Index, int Count, VideoInfo Video, double Share, CompressedVideo? Finished = null, CompressFailure? Failed = null);

internal sealed record CompressionResult(int Selected, IReadOnlyList<CompressedVideo> Done, IReadOnlyList<CompressFailure> Failures, bool Cancelled)
{
    /// <summary>The compressed-originals list of this run (in the library, or in the compressed folder without one).</summary>
    public string? RecordList { get; init; }

    public long Saved => Done.Sum(d => d.Video.Size - d.NewSize);

    public bool AnyConverted => Done.Any(d => d.Video.State == VideoState.Convert) || Failures.Any(f => f.Video.State == VideoState.Convert);

    public int NotTried => Selected - Done.Count - Failures.Count;

    /// <summary>The ones "Try again" offers: not those whose original is gone from the folder, which cannot be tried again.</summary>
    public IReadOnlyList<CompressFailure> Retryable => [.. Failures.Where(f => !f.OriginalMoved)];

    /// <summary>"Cancelled: 2 of 5 videos compressed" ("done" when a conversion was part of it).</summary>
    public string Title =>
        (Cancelled ? "Cancelled: " : "") + $"{Done.Count} of {Wording.Plural(Selected, "video")} {(AnyConverted ? "done" : "compressed")}";

    /// <summary>The lines under the title: where the originals are and what deleting them frees, conversions, failures, the rest.</summary>
    public IReadOnlyList<string> Notes()
    {
        List<string> lines = [];
        if (Done.Count > 0)
        {
            lines.Add(Saved > 0
                ? $"The originals are in {VideoCompressor.OriginalsFolder}: deleting it frees about {Wording.SizeText(Saved)} from this run. Play a few videos first, that cannot be undone."
                : $"The originals are in {VideoCompressor.OriginalsFolder}.");
        }

        if (AnyConverted)
        {
            lines.Add("Converted videos take about the same space as before; they now play everywhere.");
        }

        int moved = Failures.Count(f => f.OriginalMoved);
        if (Failures.Count > moved)
        {
            lines.Add($"{Wording.Plural(Failures.Count - moved, "video")} could not be done and stayed as they were; the Status column says why.");
        }

        List<string> recordsLeft = [.. Failures.Where(f => f.Reason == CompressionRun.RecordLeftReason).Select(f => f.Video.Path)];
        if (recordsLeft.Count > 0)
        {
            lines.Add($"{Wording.Plural(recordsLeft.Count, "line")} of {RecordList ?? VideoCompressor.CompressedListFileName} could not be deleted: " +
                $"open that file and delete the {(recordsLeft.Count == 1 ? "line" : "lines")} ending in {string.Join(" and ", recordsLeft)}, " +
                $"or a later sort may take a copy of {(recordsLeft.Count == 1 ? "that video" : "those videos")} for a duplicate.");
        }

        if (moved > 0)
        {
            lines.Add($"{Wording.Plural(moved, "original")} could not be put back and {(moved == 1 ? "is" : "are")} only in {VideoCompressor.OriginalsFolder} now: move {(moved == 1 ? "it" : "them")} back by hand.");
        }

        if (NotTried > 0)
        {
            lines.Add($"{Wording.Plural(NotTried, "video")} not tried.");
        }

        return lines;
    }
}

/// <summary>How the videos of a scan split up, for the tiles above the list.</summary>
internal sealed record ScanSummary(int Candidates, int ToConvert, int AlreadySmall, int Skipped, long PossibleSaving)
{
    public static ScanSummary Of(IEnumerable<VideoInfo> videos)
    {
        List<VideoInfo> list = [.. videos];
        return new ScanSummary(
            list.Count(v => v.State == VideoState.Candidate),
            list.Count(v => v.State == VideoState.Convert),
            list.Count(v => v.State == VideoState.AlreadySmall),
            list.Count(v => v.State is VideoState.Hdr or VideoState.Unreadable),
            list.Sum(v => v.EstimatedSaving));
    }
}

/// <summary>
/// Compresses or converts a list of videos one after the other with <see cref="VideoCompressor.CompressAsync"/>, writing
/// a line per video to <see cref="LogFileName"/>. A video that fails is left as it was and the run goes on; cancelling stops
/// the video being encoded (its original stays) and the rest are not tried.
/// </summary>
internal static class CompressionRun
{
    public const string LogFileName = "_mediadirectory-compression.csv";

    public static async Task<CompressionResult> RunAsync(
        IReadOnlyList<VideoInfo> videos, string root, string library, string encoder, bool fast,
        IProgress<CompressProgress>? progress, CancellationToken token)
    {
        string logPath = Path.Combine(root, LogFileName);
        string recordList = Path.Combine(library, VideoCompressor.CompressedListFileName);
        List<CompressedVideo> done = [];
        List<CompressFailure> failures = [];
        double total = Math.Max(0.001, videos.Sum(v => v.Seconds));
        double finished = 0;

        try
        {
            for (int i = 0; i < videos.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                VideoInfo video = videos[i];
                double before = finished;
                int index = i;
                progress?.Report(new CompressProgress(i, videos.Count, video, before / total));
                var share = new Progress<double>(part =>
                    progress?.Report(new CompressProgress(index, videos.Count, video, Math.Clamp((before + part * video.Seconds) / total, 0, 1))));

                try
                {
                    (string newPath, long size) = await VideoCompressor.CompressAsync(video, root, library, encoder, fast, share, token).ConfigureAwait(false);
                    var result = new CompressedVideo(video, newPath, size);
                    done.Add(result);
                    Log(logPath, video, video.State == VideoState.Convert ? "converted to mp4" : "compressed", size, "");
                    progress?.Report(new CompressProgress(i, videos.Count, video, (before + video.Seconds) / total, Finished: result));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    var failure = new CompressFailure(video, Explain(ex), ex.Message);
                    failures.Add(failure);
                    Log(logPath, video, failure.Reason, video.Size, failure.Detail);
                    progress?.Report(new CompressProgress(i, videos.Count, video, (before + video.Seconds) / total, Failed: failure));
                }

                finished += video.Seconds;
            }
        }
        catch (OperationCanceledException)
        {
            return new CompressionResult(videos.Count, done, failures, Cancelled: true) { RecordList = recordList };
        }

        return new CompressionResult(videos.Count, done, failures, Cancelled: false) { RecordList = recordList };
    }

    /// <summary>The reason given when the original is in the originals folder and the new copy did not take its place.</summary>
    public const string OriginalMovedReason = "The original is now in _originals and the new copy could not take its place: move it back by hand";

    /// <summary>The reason given when the video stayed as it was but its line in the compressed-originals list must be deleted.</summary>
    public const string RecordLeftReason = "Not compressed, delete its line in _compressed-originals.tsv by hand";

    /// <summary>A reason a person can act on, from the exception <see cref="VideoCompressor.CompressAsync"/> threw.</summary>
    public static string Explain(Exception ex) => ex.Message switch
    {
        var m when m.Contains("could not be put back") => OriginalMovedReason,
        var m when m.Contains(VideoCompressor.RecordLeftMarker) => RecordLeftReason,
        var m when m.Contains("not smaller") => "Already efficient: the new copy was not smaller",
        var m when m.Contains("does not match") => "The new copy lost length or sound, so it was discarded",
        var m when m.Contains("missing part of the picture") => "The new copy lost part of the picture, so it was discarded",
        var m when m.Contains("missing part of the sound") => "The new copy lost part of the sound, so it was discarded",
        var m when m.Contains("disk space") => "Not enough free disk space",
        var m when m.Contains("already holds") => "An original with this name is already in _originals",
        var m when m.Contains("already exists") => "Another file with the new name already exists",
        var m when m.StartsWith("ffmpeg failed", StringComparison.Ordinal) => "The encoder failed on this video",
        _ => "Could not be processed",
    };

    /// <summary>
    /// Adds a line to the log. While it is locked (open in Excel) the line goes to "… (2).csv" instead; the log is
    /// best effort and never stops the run.
    /// </summary>
    internal static void Log(string path, VideoInfo video, string result, long sizeAfter, string detail)
    {
        string line = string.Join(CsvField.Separator,
            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            CsvField.Quoted(video.Path), CsvField.Quoted(CsvField.Clean(result)), video.Size, sizeAfter,
            CsvField.Quoted(CsvField.Clean(detail))) + Environment.NewLine;

        foreach (string target in new[] { path, Path.ChangeExtension(path, null) + " (2).csv" })
        {
            try
            {
                if (!File.Exists(target))
                {
                    File.WriteAllText(target, $"date;file;result;bytes before;bytes after;detail{Environment.NewLine}", new UTF8Encoding(true));
                }

                File.AppendAllText(target, line);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
