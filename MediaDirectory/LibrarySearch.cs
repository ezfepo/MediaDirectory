namespace MediaDirectory;

/// <summary>What the Near duplicates page can look for in a folder that is already sorted.</summary>
internal enum FindKind { LesserCopies, ExactCopies, Memes, Doubtful }

/// <summary>
/// A file found by the search, to be shown before anything moves. <see cref="Size"/> and <see cref="Ticks"/> are those of the
/// moment it was read: a file that changed since is not moved. <see cref="Kept"/> is the file an exact copy is a copy of.
/// </summary>
internal sealed record FoundFile(FindKind Kind, string Path, long Size, long Ticks, string Reason, KeptFile? Kept = null)
{
    public bool IsVideo => MediaOrganizer.IsVideo(Path);
}

internal sealed record KeptFile(string Path, long Size, long Ticks);

/// <param name="Kinds">What to look for.</param>
internal sealed record LibrarySearchRequest(NearDuplicateRequest Copies, IReadOnlySet<FindKind> Kinds);

/// <summary>What a search found. Nothing is moved by it.</summary>
internal sealed record LibrarySearchResult(IReadOnlySet<FindKind> Kinds, NearDuplicateResult Lesser, IReadOnlyList<FoundFile> Found)
{
    /// <summary>Files looked at for memes and doubtful files, and those that could not be read.</summary>
    public int ContentScanned { get; init; }
    public int ContentUnreadable { get; init; }

    /// <summary>Cancelled while looking for memes: what was found until then is shown.</summary>
    public bool Stopped { get; init; }

    /// <summary>Windows has no face detection or OCR here: only the names were looked at.</summary>
    public bool ClassifierUnavailable { get; init; }

    /// <summary>WhatsApp videos could not be looked at: ffmpeg is missing.</summary>
    public bool VideosNotChecked { get; init; }

    /// <summary>Memes and doubtful files left out because the person chose to keep them (<see cref="KeptFiles"/>).</summary>
    public int Kept { get; init; }

    public int Count(FindKind kind) => kind == FindKind.LesserCopies ? Lesser.Candidates.Count : Found.Count(f => f.Kind == kind);
}

/// <summary>
/// The search behind the Near duplicates page: lesser copies (<see cref="NearDuplicateSearch"/>), exact copies
/// (<see cref="ExactCopies"/>), memes and doubtful files (<see cref="ContentSearch"/>), one after the other, the longest last.
/// It never moves anything.
/// </summary>
internal static class LibrarySearch
{
    /// <summary>The side folder the files of a kind go to.</summary>
    public static string FolderOf(FindKind kind) => kind switch
    {
        FindKind.ExactCopies => MediaOrganizer.DuplicatesFolder,
        FindKind.Memes => MediaOrganizer.ClassifiedFolder,
        FindKind.Doubtful => MediaOrganizer.ReviewFolder,
        _ => SimilarFinder.SimilarFolder,
    };

    public static string Title(FindKind kind) => kind switch
    {
        FindKind.ExactCopies => "Exact copies",
        FindKind.Memes => "Memes and flyers",
        FindKind.Doubtful => "Doubtful files",
        _ => "Lesser copies",
    };

    /// <summary>
    /// Whether the files of a kind start ticked. Only copies do: another file stays. Measured on a real library, what the text
    /// finds includes birthday invitations and photos of signs, which the person may want to keep.
    /// </summary>
    public static bool StartsTicked(FindKind kind) => kind is FindKind.LesserCopies or FindKind.ExactCopies;

    /// <param name="createReader">Makes what reads pictures (one per worker); tests pass their own.</param>
    public static async Task<LibrarySearchResult> RunAsync(LibrarySearchRequest request, IProgress<ScanProgress>? progress,
        CancellationToken token = default, Func<Task<IContentReader?>>? createReader = null)
    {
        NearDuplicateResult lesser = request.Kinds.Contains(FindKind.LesserCopies)
            ? await NearDuplicateSearch.RunAsync(request.Copies, progress, token).ConfigureAwait(false)
            : new([], 0, 0, 0, false, []);

        List<FoundFile> found = [];
        if (request.Kinds.Contains(FindKind.ExactCopies))
        {
            found.AddRange(ExactCopies.Find(request.Copies.Root, request.Copies.Media, progress, token));
        }

        var result = new LibrarySearchResult(request.Kinds, lesser, found);
        if (!request.Kinds.Contains(FindKind.Memes) && !request.Kinds.Contains(FindKind.Doubtful))
        {
            return result;
        }

        ContentResult content = await ContentSearch.RunAsync(request.Copies.Root, request.Copies.Media, progress, token, createReader).ConfigureAwait(false);
        KeptFiles kept = KeptFiles.Load(request.Copies.Root);
        List<FoundFile> wanted = [.. content.Found.Where(f => request.Kinds.Contains(f.Kind))];
        List<FoundFile> shown = [.. wanted.Where(f => !kept.Contains(f))];
        found.AddRange(shown);
        return result with
        {
            Kept = wanted.Count - shown.Count,
            ContentScanned = content.Scanned,
            ContentUnreadable = content.Unreadable,
            Stopped = content.Stopped,
            ClassifierUnavailable = content.ClassifierUnavailable,
            VideosNotChecked = content.VideosNotChecked,
        };
    }

    /// <summary>
    /// The photos and videos to look at under a folder: not in side folders ("_..."), nor through links and junctions (the same
    /// file would look like a copy of itself), nor those only in the cloud (reading would download them).
    /// </summary>
    internal static IEnumerable<FileInfo> Files(string root, NearDuplicateMedia media)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.Offline | FileAttributes.ReparsePoint,
        };
        return new DirectoryInfo(root).EnumerateFiles("*", options).Where(f =>
            MediaOrganizer.IsSupported(f.Name) && f.Length > 0 &&
            (f.Attributes & DuplicateFinder.RecallOnDataAccess) == 0 &&
            (MediaOrganizer.IsVideo(f.Name) ? NearDuplicateSearch.IncludesVideos(media) : NearDuplicateSearch.IncludesPictures(media)) &&
            !SimilarFinder.IsInSideFolder(root, f.FullName));
    }

    /// <summary>One line on what was found: "196 lesser copies, 12 exact copies and 310 memes and flyers".</summary>
    public static string Describe(LibrarySearchResult result, NearDuplicateMedia media)
    {
        if (result.Kinds.Count == 1 && result.Kinds.Contains(FindKind.LesserCopies))
        {
            return NearDuplicateSearch.Describe(result.Lesser, media);
        }

        List<string> parts = [.. Enum.GetValues<FindKind>().Where(result.Kinds.Contains).Select(k => CountText(k, result.Count(k)))];
        return parts.Count == 1 ? parts[0] : string.Join(", ", parts.SkipLast(1)) + " and " + parts[^1];
    }

    /// <summary>"1 exact copy", "no doubtful files".</summary>
    public static string CountText(FindKind kind, int count)
    {
        (string one, string many) = kind switch
        {
            FindKind.ExactCopies => ("exact copy", "exact copies"),
            FindKind.Memes => ("meme or flyer", "memes and flyers"),
            FindKind.Doubtful => ("doubtful file", "doubtful files"),
            _ => ("lesser copy", "lesser copies"),
        };
        return count == 0 ? $"no {many}" : count == 1 ? $"1 {one}" : $"{count} {many}";
    }

    /// <summary>What the person should know about the search, one line each.</summary>
    public static List<string> Notes(LibrarySearchResult result)
    {
        List<string> notes = [];
        if (result.Stopped)
        {
            notes.Add("Stopped before the end: this is what was found until then. The next search goes on from there.");
        }

        if (result.Lesser.VideosSkipped)
        {
            notes.Add("Videos were skipped in the search for lesser copies: ffmpeg was not found.");
        }

        if (result.VideosNotChecked)
        {
            notes.Add("WhatsApp videos were not checked for ads and text: ffmpeg was not found.");
        }

        if (result.ClassifierUnavailable)
        {
            notes.Add("Text in pictures could not be looked at on this Windows install, so only the names were checked.");
        }

        if (result.Kept > 0)
        {
            notes.Add($"{Wording.Plural(result.Kept, "file")} you chose to keep {(result.Kept == 1 ? "is" : "are")} not shown.");
        }

        int unreadable = Math.Max(result.Lesser.Unreadable, result.ContentUnreadable); // the same files, mostly
        if (unreadable > 0)
        {
            notes.Add($"{Wording.Plural(unreadable, "file")} could not be read (damaged, or a format this Windows cannot open).");
        }

        return notes;
    }

    /// <summary>What a stage is doing, for the title over the progress bar.</summary>
    public static string StageText(ScanProgress p)
    {
        bool counting = p.Total > 0;
        return p.Stage switch
        {
            ScanStage.ReadingPictures => counting ? $"Reading pictures: {p.Done} of {p.Total}" : "No pictures to read",
            ScanStage.ComparingPictures => "Comparing the pictures...",
            ScanStage.ReadingVideos => counting ? $"Reading videos: {p.Done} of {p.Total}" : "No videos to read",
            ScanStage.ComparingVideos => "Comparing the videos...",
            ScanStage.CheckingExactCopies => counting ? $"Checking exact copies: {p.Done} of {p.Total}" : "Looking for exact copies...",
            _ => counting ? $"Looking for memes, flyers and text: {p.Done} of {p.Total}" : "Looking for memes and flyers...",
        };
    }

    /// <summary>"Move 3 files to _memes_and_flyers".</summary>
    public static string MoveButtonText(FindKind kind, int count) => $"Move {Wording.Plural(count, "file")} to {FolderOf(kind)}";

    public static string MoveQuestion(string root, FindKind kind, int count) =>
        $"Move {Wording.Plural(count, "file")} to {Path.Combine(root, FolderOf(kind))}? Nothing is deleted, and Review folders can put them back.";

    /// <summary>The title and note after moving files of a kind.</summary>
    public static (string Title, string Note) DescribeMove(FindKind kind, int moved, int failed) =>
    (
        $"Moved {Wording.Plural(moved, "file")} to {FolderOf(kind)}",
        failed > 0
            ? $"{Wording.Plural(failed, "file")} not moved (gone, changed since the search, locked, or the file it is a copy of is gone); what was not moved stays where it was."
            : "Every move is in the move log, with where the file was. Review folders can put them back."
    );
}
