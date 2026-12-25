namespace MediaDirectory;

/// <summary>Which files a near-duplicate search looks at.</summary>
internal enum NearDuplicateMedia { Pictures, Videos, Both }

internal sealed record NearDuplicateRequest(
    string Root,
    NearDuplicateMedia Media,
    int MaxDistance = SimilarityRules.DefaultMaxDistance,
    double MinDifference = SimilarityRules.DefaultMinDifference);

/// <summary>
/// What a search found. Nothing is moved by it: the candidates are shown for review first.
/// <paramref name="VideosSkipped"/> is true when videos were asked for but ffmpeg is not installed.
/// </summary>
internal sealed record NearDuplicateResult(
    IReadOnlyList<SimilarCandidate> Candidates,
    int PicturesScanned,
    int VideosScanned,
    int Unreadable,
    bool VideosSkipped,
    IReadOnlyList<string> Reports)
{
    public int PictureCopies => Candidates.Count(c => !c.IsVideo);

    public int VideoCopies => Candidates.Count(c => c.IsVideo);
}

/// <summary>
/// The search behind the Near duplicates page: pictures, videos or both, one after the other. The reports
/// (<c>_similar-report.csv</c>, <c>_similar-videos-report.csv</c>) are written when something was found.
/// </summary>
internal static class NearDuplicateSearch
{
    /// <summary>Whether ffmpeg and ffprobe can be started. A seam so tests decide.</summary>
    internal static Func<bool> VideoToolAvailable { get; set; } = VideoCompressor.IsToolAvailable;

    public static bool IncludesPictures(NearDuplicateMedia media) => media != NearDuplicateMedia.Videos;

    public static bool IncludesVideos(NearDuplicateMedia media) => media != NearDuplicateMedia.Pictures;

    /// <summary>Whether a report lists video copies (otherwise picture copies).</summary>
    public static bool IsVideoReport(string path) =>
        string.Equals(Path.GetFileName(path), VideoSimilarity.ReportFileName, StringComparison.OrdinalIgnoreCase);

    /// <summary>The link that opens a report, named after what it lists.</summary>
    public static string ReportLinkText(string path) =>
        IsVideoReport(path) ? "Video copies list (CSV)" : "Picture copies list (CSV)";

    public static async Task<NearDuplicateResult> RunAsync(NearDuplicateRequest request, IProgress<ScanProgress>? progress,
        CancellationToken token = default)
    {
        List<SimilarCandidate> candidates = [];
        List<string> reports = [];
        int pictures = 0;
        int videos = 0;
        int unreadable = 0;
        bool videosSkipped = false;

        if (IncludesPictures(request.Media))
        {
            SimilarSummary summary = await SimilarFinder.RunAsync(
                new SimilarOptions(request.Root, MoveCopies: false, request.MaxDistance, request.MinDifference), null, token, progress).ConfigureAwait(false);
            pictures = summary.ImagesScanned;
            unreadable += summary.Unreadable;
            candidates.AddRange(summary.Matches.Select(SimilarCandidate.From));
            if (summary.Matches.Count > 0)
            {
                reports.Add(SimilarFinder.WriteReport(request.Root, summary.Matches));
            }
        }

        if (IncludesVideos(request.Media))
        {
            if (VideoToolAvailable())
            {
                VideoSimilarSummary summary = await VideoSimilarity.RunAsync(
                    new VideoSimilarOptions(request.Root, MoveCopies: false, MinDifference: request.MinDifference), null, token, progress).ConfigureAwait(false);
                videos = summary.VideosScanned;
                unreadable += summary.Unreadable;
                candidates.AddRange(summary.Matches.Select(SimilarCandidate.From));
                if (summary.Matches.Count > 0)
                {
                    reports.Add(VideoSimilarity.WriteReport(request.Root, summary.Matches));
                }
            }
            else
            {
                videosSkipped = true;
            }
        }

        return new NearDuplicateResult(candidates, pictures, videos, unreadable, videosSkipped, reports);
    }

    /// <summary>One line about the search, such as "4 lesser copies among 120 pictures and 8 videos".</summary>
    public static string Describe(NearDuplicateResult result, NearDuplicateMedia media)
    {
        List<string> read = [];
        if (IncludesPictures(media))
        {
            read.Add(Wording.Plural(result.PicturesScanned, "picture"));
        }

        if (IncludesVideos(media) && !result.VideosSkipped)
        {
            read.Add(Wording.Plural(result.VideosScanned, "video"));
        }

        string among = read.Count == 0 ? "" : " among " + string.Join(" and ", read);
        return result.Candidates.Count switch
        {
            0 => $"No lesser copies{among}",
            1 => $"1 lesser copy{among}",
            int n => $"{n} lesser copies{among}",
        };
    }

    /// <summary>"Move 3 copies to _similar", or "Move 5 files" when kept files go too.</summary>
    public static string MoveButtonText(IReadOnlyCollection<SimilarCandidate> asked)
    {
        int keepers = Keepers(asked).Count;
        string what = keepers > 0 ? Wording.Plural(asked.Count + keepers, "file") : asked.Count == 1 ? "1 copy" : $"{asked.Count} copies";
        return $"Move {what} to {SimilarFinder.SimilarFolder}";
    }

    /// <summary>
    /// The question before moving. When kept files go too, it says so, and how many of their other copies (in
    /// <paramref name="all"/>, the whole list) stay without them.
    /// </summary>
    public static string MoveQuestion(string root, IReadOnlyCollection<SimilarCandidate> asked, IEnumerable<SimilarCandidate> all)
    {
        HashSet<string> keepers = Keepers(asked);
        string text = $"Move {Wording.Plural(asked.Count + keepers.Count, "file")} to {Path.Combine(root, SimilarFinder.SimilarFolder)}? Nothing is deleted.";
        int reviewed = asked.Count(a => a.IsReviewedCopy);
        if (reviewed > 0)
        {
            text += Environment.NewLine + Environment.NewLine +
                (reviewed == 1 ? "1 of them is in a reviewed day folder." : $"{reviewed} of them are in reviewed day folders.");
        }

        if (keepers.Count == 0)
        {
            return text;
        }

        text += Environment.NewLine + Environment.NewLine + (keepers.Count == 1 ? "1 of them is a kept file." : $"{keepers.Count} of them are kept files.");
        HashSet<string> copies = new(asked.Select(a => a.CopyPath), StringComparer.OrdinalIgnoreCase);
        int staying = all.Count(c => keepers.Contains(c.KeeperPath) && !copies.Contains(c.CopyPath));
        return staying == 0
            ? text
            : text + (staying == 1 ? " 1 other copy of it, not ticked, stays where it is." : $" {staying} other copies, not ticked, stay where they are.");
    }

    /// <summary>The kept files to move too, each once: several copies can share one.</summary>
    private static HashSet<string> Keepers(IEnumerable<SimilarCandidate> asked) =>
        new(asked.Where(a => a.MoveKeeper).Select(a => a.KeeperPath), StringComparer.OrdinalIgnoreCase);

    /// <summary>The title and note after moving the checked copies to <see cref="SimilarFinder.SimilarFolder"/>.</summary>
    public static (string Title, string Note) DescribeMove(int moved, int failed) =>
    (
        $"Moved {Wording.Plural(moved, "file")} to {SimilarFinder.SimilarFolder}",
        failed > 0
            ? $"{Wording.Plural(failed, "file")} not moved (missing, kept file gone, locked or in a reviewed folder); what was not moved stays where it was."
            : "Every move is in the move log, with the file it was a copy of."
    );
}
