using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace MediaDirectory;

/// <summary>
/// A file the app set aside: in <see cref="Folder"/> (_review, _memes_and_flyers, _duplicates or _similar) under
/// <see cref="SortedFolder"/>, the folder that was sorted or searched. <see cref="CameFrom"/> is where a near-duplicate
/// copy, or a file taken out of the library, was before; <see cref="Kept"/> the file it is a copy of (a _similar or _duplicates file);
/// both from the logs. <see cref="Reviewed"/> means "Keep here" was chosen for it. <see cref="RecycleProblem"/> says why it
/// cannot go to the Recycle Bin, or is null when it can.
/// </summary>
internal sealed record ReviewItem(string Path, string Folder, string SortedFolder, string Reason, string? CameFrom, bool Reviewed)
{
    public string? Kept { get; init; }

    /// <summary>The kept file was moved to _similar too, so the person wanted neither: its copies need not wait for it.</summary>
    public bool KeeperSetAside { get; init; }

    /// <summary>
    /// It was taken out of a sorted library (Near duplicates), not sorted here: it only goes back to where it was
    /// (<see cref="CameFrom"/>), never to a day folder worked out again.
    /// </summary>
    public bool FromLibrary { get; init; }

    public string? RecycleProblem { get; init; }

    public string Name => System.IO.Path.GetFileName(Path);

    public bool IsVideo => VideoCompressor.IsVideo(Path);

    /// <summary>A copy of another file: it only goes to the Recycle Bin while that file is there.</summary>
    public bool IsCopy => Folder.Equals(SimilarFinder.SimilarFolder, StringComparison.OrdinalIgnoreCase) ||
        Folder.Equals(MediaOrganizer.DuplicatesFolder, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Which action a <see cref="ReviewOutcome"/> is about.</summary>
internal enum ReviewVerb { Back, Kept, Recycled }

/// <summary>What a batch of review actions did.</summary>
internal sealed record ReviewOutcome(int Done, IReadOnlyList<(ReviewItem Item, string Reason)> NotDone, string? Stopped)
{
    public IReadOnlyList<ReviewItem> DoneItems { get; init; } = [];
}

/// <summary>
/// The Review folders page without its window: finds the files set aside in a folder tree, and moves them back, marks them
/// as reviewed or sends them to the Recycle Bin. Every move and deletion is written to <see cref="LogFileName"/> in the
/// searched folder; the log is opened before the first file is touched, so nothing happens when it cannot be written.
/// Nothing is ever overwritten, and nothing is deleted for good: the Recycle Bin is used only where Windows will really
/// keep the file there, and a copy only while the file it is a copy of is still there (or was set aside too).
/// </summary>
internal static class ReviewFolders
{
    public const string LogFileName = "_review-log.csv";
    public const string ReviewedListName = "_reviewed.txt";
    private const string DuplicatePrefix = "exact duplicate of ";

    /// <summary>The app's side folders whose files can be reviewed, in the order of the page's filters.</summary>
    public static readonly string[] Folders =
        [MediaOrganizer.ReviewFolder, MediaOrganizer.ClassifiedFolder, MediaOrganizer.DuplicatesFolder, SimilarFinder.SimilarFolder];

    /// <summary>Whether Windows would keep this file in a Recycle Bin (not delete it for good). A seam so tests decide.</summary>
    internal static Func<string, bool> RecycleBinAvailable { get; set; } = HasRecycleBin;

    /// <summary>Sends one file to the Recycle Bin; false when Windows did not. A seam so tests decide.</summary>
    internal static Func<string, bool> SendToRecycleBin { get; set; } = Recycle;

    /// <summary>The window that owns anything Windows shows while recycling (set by the page).</summary>
    internal static IntPtr OwnerWindow { get; set; }

    /// <summary>The files set aside anywhere under <paramref name="root"/>, with why they were and where they came from.</summary>
    public static List<ReviewItem> Find(string root, CancellationToken token = default) =>
        FindIn(LibraryIndex.Walk(root, token).SideFolders, token);

    /// <summary>How many media files in these side folders wait for review (not kept here); reads only the folder lists.</summary>
    public static int CountWaiting(IEnumerable<string> sideFolders)
    {
        int count = 0;
        foreach (string side in sideFolders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(side))
            {
                continue;
            }

            HashSet<string> reviewed = ReadReviewed(side);
            count += Directory.EnumerateFiles(side).Select(Path.GetFileName).Count(n => IsMedia(n!) && !reviewed.Contains(n!));
        }

        return count;
    }

    /// <summary>The files set aside in these side folders (those that are gone are skipped).</summary>
    public static List<ReviewItem> FindIn(IEnumerable<string> sideFolders, CancellationToken token = default)
    {
        List<ReviewItem> items = [];
        foreach (string side in sideFolders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            if (!Directory.Exists(side))
            {
                continue;
            }

            string folder = Path.GetFileName(side);
            string sorted = Path.GetDirectoryName(side)!;
            bool similarFolder = folder.Equals(SimilarFinder.SimilarFolder, StringComparison.OrdinalIgnoreCase);
            HashSet<string> reviewed = ReadReviewed(side);
            Dictionary<string, (string Date, string Reason)> reasons = similarFolder ? [] : SortReasons(sorted, folder);
            Dictionary<string, LibraryOrigin> library = similarFolder ? [] : LibraryOrigins(sorted, folder);
            Dictionary<string, SimilarOrigin> similar = similarFolder ? SimilarOrigins(sorted) : [];

            foreach (string file in Directory.EnumerateFiles(side))
            {
                string name = Path.GetFileName(file);
                if (!IsMedia(name))
                {
                    continue; // the lists and logs kept in the folder
                }

                string reason;
                string? cameFrom = null;
                string? kept = null;
                bool keeperSetAside = false;
                bool fromLibrary = false;
                if (similar.TryGetValue(name, out SimilarOrigin? origin))
                {
                    keeperSetAside = origin.KeeperSetAside;
                    cameFrom = origin.Copy;
                    kept = origin.Kept;
                    reason = origin.IsKeeper ? SimilarFinder.KeeperMovedReason
                        : origin.Kept is null ? "smaller copy" : $"smaller copy of {Path.GetFileName(origin.Kept)}";
                }
                else if (library.TryGetValue(name, out LibraryOrigin? taken) &&
                    (!reasons.TryGetValue(name, out var sortedHere) || string.CompareOrdinal(taken.Date, sortedHere.Date) >= 0))
                {
                    fromLibrary = true;
                    cameFrom = taken.CameFrom;
                    kept = taken.Kept;
                    reason = taken.Reason;
                }
                else
                {
                    reason = reasons.GetValueOrDefault(name).Reason ?? reasons.GetValueOrDefault(WithoutCopyNumber(name)).Reason ??
                        (similarFolder ? "smaller copy" : "");
                    if (reason.StartsWith(DuplicatePrefix, StringComparison.Ordinal))
                    {
                        kept = reason[DuplicatePrefix.Length..].Trim();
                    }
                }

                var item = new ReviewItem(file, folder, sorted, reason, cameFrom, reviewed.Contains(name)) { Kept = kept, KeeperSetAside = keeperSetAside, FromLibrary = fromLibrary };
                items.Add(item with { RecycleProblem = WhyNotRecycle(item) });
            }
        }

        return [.. items.OrderBy(i => i.Path, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Where "Back to day folder" puts a file: a _similar copy, or a file taken out of the library, back where it came from;
    /// any other into its day folder under the folder that was sorted, dated as the sort does. Null when the origin is not known.
    /// </summary>
    public static string? BackTarget(ReviewItem item, bool groupByMonth)
    {
        if (item.FromLibrary || item.Folder.Equals(SimilarFinder.SimilarFolder, StringComparison.OrdinalIgnoreCase))
        {
            return item.CameFrom;
        }

        (DateTime date, _) = MediaOrganizer.GetEarliestDate(item.SortedFolder, FileTimes.Of(item.Path), item.Name,
            MediaMetadata.Read(item.Path).DateTaken);
        string day = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string folder = groupByMonth ? Path.Combine(date.ToString("yyyy-MM", CultureInfo.InvariantCulture), day) : day;
        return Path.Combine(item.SortedFolder, folder, item.Name);
    }

    /// <summary>Why this file cannot go to the Recycle Bin now; null when it can.</summary>
    public static string? WhyNotRecycle(ReviewItem item)
    {
        if (!RecycleBinAvailable(item.Path))
        {
            return "Windows would delete it for good here (no Recycle Bin on this drive or folder, the bin is off, or the file is " +
                "bigger than the bin), so it is never deleted from Media Directory";
        }

        if (item.IsCopy && !item.KeeperSetAside)
        {
            if (item.Kept is null)
            {
                return "the file it is a copy of is not known, so this copy is kept";
            }

            if (!File.Exists(item.Kept))
            {
                return $"the file it is a copy of ({Path.GetFileName(item.Kept)}) is not there anymore, so this copy is kept";
            }
        }

        return null;
    }

    /// <summary>The page's note when some checked files cannot go to the Recycle Bin; null when all can.</summary>
    public static string? WhyNotRecycle(IEnumerable<ReviewItem> items) =>
        items.FirstOrDefault(i => i.RecycleProblem is not null) is { } item
            ? $"Move to Recycle Bin is off: {item.Name}: {item.RecycleProblem}. Delete it in Explorer if you are sure."
            : null;

    /// <summary>Moves each file to its <see cref="BackTarget"/>, never over a file that is already there.</summary>
    public static ReviewOutcome MoveBack(string root, IEnumerable<ReviewItem> items, bool groupByMonth,
        CancellationToken token = default, Func<string, StreamWriter>? openLog = null, Action<int, int>? progress = null)
    {
        return Run(root, items, token, openLog, item =>
        {
            if (BackTarget(item, groupByMonth) is not { } target)
            {
                return (null, "where it came from is not known (no usable line in the move log)");
            }

            if (File.Exists(target) || Directory.Exists(target))
            {
                return (null, $"a file with that name is already in {Path.GetDirectoryName(target)}");
            }

            return (target, null);
        }, "back", progress);
    }

    /// <summary>Sends each file to the Recycle Bin, only where Windows keeps it there and, for a copy, while its original is there.</summary>
    public static ReviewOutcome MoveToRecycleBin(string root, IEnumerable<ReviewItem> items,
        CancellationToken token = default, Func<string, StreamWriter>? openLog = null, Action<int, int>? progress = null) =>
        Run(root, items, token, openLog, item => WhyNotRecycle(item) is { } why ? (null, why) : ("", null), "recycled", progress);

    /// <summary>
    /// Marks the files as reviewed ("Keep here"): they stay where they are and are not listed again, unless the Reviewed
    /// filter is on. Names of files no longer in the folder are dropped from its list.
    /// </summary>
    public static ReviewOutcome KeepHere(IEnumerable<ReviewItem> items)
    {
        List<(ReviewItem, string)> notDone = [];
        List<ReviewItem> done = [];
        foreach (IGrouping<string, ReviewItem> group in items.GroupBy(i => Path.GetDirectoryName(i.Path)!, StringComparer.OrdinalIgnoreCase))
        {
            HashSet<string> names = ReadReviewed(group.Key);
            names.RemoveWhere(n => !File.Exists(Path.Combine(group.Key, n)));
            names.UnionWith(group.Select(i => i.Name));
            if (WriteReviewed(group.Key, names) is { } error)
            {
                notDone.AddRange(group.Select(i => (i, $"{ReviewedListName} could not be written ({error})")));
            }
            else
            {
                done.AddRange(group);
            }
        }

        return new(done.Count, notDone, null) { DoneItems = done };
    }

    /// <summary>The line the page shows after an action: what was done, what was not and why (the first few).</summary>
    public static string Describe(ReviewOutcome outcome, ReviewVerb verb)
    {
        string done = verb switch
        {
            ReviewVerb.Back => $"Moved {Wording.Plural(outcome.Done, "file")} back.",
            ReviewVerb.Recycled => $"Moved {Wording.Plural(outcome.Done, "file")} to the Recycle Bin.",
            _ => $"Marked {Wording.Plural(outcome.Done, "file")} as reviewed: they stay where they are.",
        };
        List<string> parts = [done];
        if (outcome.NotDone.Count > 0)
        {
            parts.Add($"{Wording.Plural(outcome.NotDone.Count, "file")} not done: " +
                string.Join("; ", outcome.NotDone.Take(3).Select(n => $"{n.Item.Name} ({n.Reason})")) +
                (outcome.NotDone.Count > 3 ? $"; and {outcome.NotDone.Count - 3} more." : "."));
        }

        if (outcome.Stopped is not null)
        {
            parts.Add(outcome.Stopped);
        }

        return string.Join(" ", parts);
    }

    /// <summary>
    /// Does one action per file in order, writing a log row after each. The files are listed again first, so each is acted on
    /// as it is now (a file gone, or a log changed since the page listed it, is not taken on trust). <paramref name="plan"/>
    /// gives the target path ("" for the Recycle Bin) or why not. A move whose row cannot be written is undone and the run stops.
    /// </summary>
    private static ReviewOutcome Run(string root, IEnumerable<ReviewItem> items, CancellationToken token,
        Func<string, StreamWriter>? openLog, Func<ReviewItem, (string? Target, string? WhyNot)> plan, string action,
        Action<int, int>? progress = null)
    {
        List<(ReviewItem, string)> notDone = [];
        List<ReviewItem> done = [];
        MediaOrganizer.CreatedFolders created = new();
        StreamWriter? log = null;
        string? stopped = null;
        // Only the folders of these files are read again: enough to act on each as it is now, without walking the library.
        List<ReviewItem> listed = [.. items];
        Dictionary<string, ReviewItem> now = FindIn(listed.Select(i => Path.GetDirectoryName(i.Path)!), token)
            .ToDictionary(i => i.Path, StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (ReviewItem asked in listed)
            {
                token.ThrowIfCancellationRequested();
                progress?.Invoke(done.Count + notDone.Count, listed.Count); // files handled so far
                if (!now.TryGetValue(asked.Path, out ReviewItem? item) || !File.Exists(item.Path))
                {
                    notDone.Add((asked, "it is not there anymore"));
                    continue;
                }

                string? target;
                string? whyNot;
                try
                {
                    (target, whyNot) = plan(item);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    (target, whyNot) = (null, ex.Message);
                }

                if (target is null)
                {
                    notDone.Add((item, whyNot!));
                    continue;
                }

                try
                {
                    log ??= (openLog ?? OpenLog)(root);
                }
                catch (IOException ex)
                {
                    stopped = ex.Message;
                    break;
                }

                if (target.Length == 0)
                {
                    if (!SendToRecycleBin(item.Path) || File.Exists(item.Path))
                    {
                        notDone.Add((item, "Windows did not move it to the Recycle Bin"));
                        continue;
                    }
                }
                else
                {
                    try
                    {
                        created.MoveInto(item.Path, target);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                    {
                        notDone.Add((item, ex.Message));
                        continue;
                    }
                }

                try
                {
                    log.WriteLine(Row(action, item.Path, target));
                    log.Flush();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    MoveLog.Discard(log);
                    log = null;
                    if (target.Length == 0)
                    {
                        done.Add(item); // in the Recycle Bin, where it can be restored; only its row is missing
                        stopped = $"{LogFileName} could not be written ({ex.Message}), so the rest was not done; {item.Name} is in the Recycle Bin.";
                        break;
                    }

                    try
                    {
                        File.Move(target, item.Path); // back where it was, so no move goes unrecorded
                        created.RemoveIfEmpty(Path.GetDirectoryName(target)!);
                        notDone.Add((item, $"{LogFileName} could not be written"));
                        stopped = $"{LogFileName} could not be written ({ex.Message}), so the rest was not done; {item.Name} was left where it was.";
                    }
                    catch (Exception undo) when (undo is IOException or UnauthorizedAccessException)
                    {
                        done.Add(item);
                        stopped = $"{LogFileName} could not be written ({ex.Message}), and {item.Name} could not be put back: it is at {target}.";
                    }

                    break;
                }

                done.Add(item);
            }
        }
        finally
        {
            try
            {
                log?.Dispose();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // every row that counts was flushed already
            }

            ForgetReviewed(done);
        }

        return new(done.Count, notDone, stopped) { DoneItems = done };
    }

    /// <summary>
    /// Takes the names of files that left their folder off its reviewed list, so a later file with the same name is offered
    /// for review. Best effort: a list that cannot be written only hides such a file under Reviewed.
    /// </summary>
    private static void ForgetReviewed(IEnumerable<ReviewItem> gone)
    {
        foreach (IGrouping<string, ReviewItem> group in gone.GroupBy(i => Path.GetDirectoryName(i.Path)!, StringComparer.OrdinalIgnoreCase))
        {
            HashSet<string> names = ReadReviewed(group.Key);
            if (names.Count > 0 && group.Any(i => names.Remove(i.Name)))
            {
                _ = WriteReviewed(group.Key, names);
            }
        }
    }

    private static string Row(string action, string from, string to) => string.Join(CsvField.Separator,
        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), action, CsvField.Of(from), CsvField.Of(to));

    /// <summary>Opens the log for appending, writing its header when new; an IOException says nothing was done.</summary>
    private static StreamWriter OpenLog(string root) =>
        MoveLog.Open(Path.Combine(root, LogFileName), "date;action;file;to", "Nothing was done");

    private static bool IsMedia(string name) =>
        !name.StartsWith('_') && (MediaOrganizer.IsSupported(name) || VideoCompressor.IsVideo(name));

    /// <summary>"IMG_1 (2).jpg" → "IMG_1.jpg": the name a file had before a copy number was added to it in a side folder.</summary>
    internal static string WithoutCopyNumber(string name)
    {
        string stem = Path.GetFileNameWithoutExtension(name);
        int open = stem.LastIndexOf(" (", StringComparison.Ordinal);
        return open > 0 && stem.EndsWith(')') && int.TryParse(stem[(open + 2)..^1], out _)
            ? stem[..open] + Path.GetExtension(name)
            : name;
    }

    /// <summary>
    /// A path written in a log under the folder the log's run looked at (<paramref name="loggedRoot"/>), put under that
    /// folder as it is now (<paramref name="root"/>): the drive letter or the folder's name may have changed since. Null when
    /// it was not under that folder, so it is never followed to another place.
    /// </summary>
    internal static string? Rebase(string loggedPath, string? loggedRoot, string root)
    {
        if (string.IsNullOrEmpty(loggedRoot) || !Path.IsPathFullyQualified(loggedPath) || !Path.IsPathFullyQualified(loggedRoot))
        {
            return null;
        }

        string prefix = Path.TrimEndingDirectorySeparator(loggedRoot) + Path.DirectorySeparatorChar;
        if (!loggedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string relative = loggedPath[prefix.Length..];
        if (relative.Length == 0 || relative.Split(Path.DirectorySeparatorChar).Any(part => part is "" or "." or ".."))
        {
            return null;
        }

        return Path.Combine(root, relative);
    }

    private static HashSet<string> ReadReviewed(string sideFolder)
    {
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            string path = Path.Combine(sideFolder, ReviewedListName);
            if (File.Exists(path))
            {
                names.UnionWith(File.ReadAllLines(path).Select(l => l.Trim()).Where(l => l.Length > 0));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // shown as not reviewed: nothing is lost
        }

        return names;
    }

    /// <summary>Writes the reviewed list; the error message when it cannot.</summary>
    private static string? WriteReviewed(string sideFolder, IEnumerable<string> names)
    {
        try
        {
            File.WriteAllLines(Path.Combine(sideFolder, ReviewedListName), names.Order(StringComparer.OrdinalIgnoreCase), new UTF8Encoding(false));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    /// <summary>File name → when and why, from the sort's run log in the sorted folder, for files sent to <paramref name="folder"/>.</summary>
    private static Dictionary<string, (string Date, string Reason)> SortReasons(string sortedFolder, string folder)
    {
        Dictionary<string, (string Date, string Reason)> reasons = new(StringComparer.OrdinalIgnoreCase);
        foreach (string[] row in ReadRows(Path.Combine(sortedFolder, MediaOrganizer.LogFileName)))
        {
            if (row.Length >= 4 && string.Equals(row[2], folder, StringComparison.OrdinalIgnoreCase))
            {
                reasons[row[1]] = (row[0], row[3]); // the latest run wins
            }
        }

        return reasons;
    }

    /// <summary>
    /// Where each file taken out of the library into <paramref name="folder"/> was, why, and the file it is a copy of, by its
    /// name there (the latest row wins). Paths outside the searched folder are null: not known.
    /// </summary>
    private static Dictionary<string, LibraryOrigin> LibraryOrigins(string searchedFolder, string folder)
    {
        Dictionary<string, LibraryOrigin> origins = new(StringComparer.OrdinalIgnoreCase);
        foreach (string[] row in ReadRows(Path.Combine(searchedFolder, SetAside.LogFileName)))
        {
            if (row.Length >= 5 && Path.GetFileName(row[2]) is { Length: > 0 } name && Path.GetDirectoryName(row[2]) is { } side &&
                Path.GetFileName(side).Equals(folder, StringComparison.OrdinalIgnoreCase))
            {
                string? loggedRoot = Path.GetDirectoryName(side); // ...\<root>\_review\<name>
                origins[name] = new(row[0], Rebase(row[1], loggedRoot, searchedFolder), row[3],
                    row[4].Length > 0 ? Rebase(row[4], loggedRoot, searchedFolder) : null);
            }
        }

        return origins;
    }

    /// <summary>What the log of files taken out of the library says of one.</summary>
    private sealed record LibraryOrigin(string Date, string? CameFrom, string Reason, string? Kept);

    /// <summary>
    /// Where each copy in _similar came from and the file it is a copy of, by its name there (the latest row wins), from the
    /// near-duplicate move log next to it. Both are put under the folder as it is now (<see cref="Rebase"/>); one that was
    /// not under the searched folder is null: not known. A kept file that was moved too has a row of its own; a later copy
    /// of it means it was put back in between.
    /// </summary>
    private static Dictionary<string, SimilarOrigin> SimilarOrigins(string searchedFolder)
    {
        Dictionary<string, SimilarOrigin> origins = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> setAside = new(StringComparer.OrdinalIgnoreCase);
        foreach (string[] row in ReadRows(Path.Combine(searchedFolder, SimilarFinder.LogFileName)))
        {
            if (row.Length >= 8 && Path.GetFileName(row[7]) is { Length: > 0 } name)
            {
                string? loggedRoot = Path.GetDirectoryName(Path.GetDirectoryName(row[7])); // ...\<root>\_similar\<name>
                bool isKeeper = SimilarFinder.IsKeeperRow(row);
                string? kept = isKeeper ? null : Rebase(row[0], loggedRoot, searchedFolder);
                origins[name] = new(Rebase(row[1], loggedRoot, searchedFolder), kept, isKeeper, isKeeper);
                if (isKeeper && origins[name].Copy is { } keeper)
                {
                    setAside.Add(keeper);
                }
                else if (kept is not null)
                {
                    setAside.Remove(kept);
                }
            }
        }

        return origins.ToDictionary(o => o.Key,
            o => o.Value.Kept is { } k && setAside.Contains(k) ? o.Value with { KeeperSetAside = true } : o.Value, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>What the move log says of a file in _similar.</summary>
    private sealed record SimilarOrigin(string? Copy, string? Kept, bool IsKeeper, bool KeeperSetAside);

    private static IEnumerable<string[]> ReadRows(string csv)
    {
        string[] lines;
        try
        {
            lines = File.Exists(csv) ? File.ReadAllLines(csv) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lines = []; // no reasons shown: nothing else depends on them
        }

        return lines.Skip(1).Select(CsvField.Split);
    }

    /// <summary>
    /// True only where Windows really keeps a deleted file in a Recycle Bin: a fixed local disk reached by its own letter
    /// (no network share, removable drive, SUBST drive, junction, link or mounted folder on the way), whose bin is on and
    /// big enough for the file.
    /// </summary>
    private static bool HasRecycleBin(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            string? drive = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(drive) || drive.StartsWith(@"\\", StringComparison.Ordinal) || !File.Exists(full))
            {
                return false;
            }

            if (ThroughReparsePoint(full, drive) || !SameVolume(full, drive))
            {
                return false;
            }

            long capacity = DriveBins.GetOrAdd(drive.ToUpperInvariant(), BinCapacity);
            return new FileInfo(full).Length <= capacity;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
            or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>Bytes a drive's Recycle Bin takes, 0 when it has none (worked out once per drive while the app runs).</summary>
    private static readonly ConcurrentDictionary<string, long> DriveBins = new();

    private static long BinCapacity(string drive)
    {
        try
        {
            var info = new DriveInfo(drive);
            if (info.DriveType != DriveType.Fixed || IsSubst(drive) || PolicyNoRecycle())
            {
                return 0;
            }

            // Per volume: "Don't move files to the Recycle Bin" and the custom size, in MB (Recycle Bin properties).
            long? customMb = null;
            if (VolumeGuid(drive) is { } guid)
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\{guid}");
                if (key?.GetValue("NukeOnDelete") is int nuke && nuke != 0)
                {
                    return 0;
                }

                if (key?.GetValue("MaxCapacity") is int mb && mb > 0)
                {
                    customMb = mb;
                }
            }

            // Without a custom size, Windows gives the bin a share of the disk; 5% is on the safe side of its defaults.
            return customMb is { } size ? size * 1024 * 1024 : info.TotalSize / 20;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            return 0;
        }
    }

    private static bool PolicyNoRecycle()
    {
        foreach (RegistryKey hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using RegistryKey? key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer");
            if (key?.GetValue("NoRecycleFiles") is int value && value != 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the file or a folder on the way to it is a junction, link or mounted folder.</summary>
    private static bool ThroughReparsePoint(string full, string drive)
    {
        if (File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint))
        {
            return true;
        }

        for (DirectoryInfo? folder = new FileInfo(full).Directory; folder is not null; folder = folder.Parent)
        {
            if (string.Equals(Path.TrimEndingDirectorySeparator(folder.FullName), Path.TrimEndingDirectorySeparator(drive), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SameVolume(string full, string drive)
    {
        var volume = new StringBuilder(261);
        return GetVolumePathName(full, volume, volume.Capacity) &&
            string.Equals(Path.TrimEndingDirectorySeparator(volume.ToString()), Path.TrimEndingDirectorySeparator(drive), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A SUBST drive points at a folder of another drive; Windows deletes from it for good.</summary>
    private static bool IsSubst(string drive)
    {
        var target = new StringBuilder(1024);
        return QueryDosDevice(drive.TrimEnd('\\'), target, target.Capacity) > 0 &&
            target.ToString().StartsWith(@"\??\", StringComparison.Ordinal);
    }

    private static string? VolumeGuid(string drive)
    {
        var name = new StringBuilder(64);
        if (!GetVolumeNameForVolumeMountPoint(drive, name, name.Capacity))
        {
            return null;
        }

        string text = name.ToString(); // \\?\Volume{guid}\
        int open = text.IndexOf('{');
        int close = text.IndexOf('}');
        return open >= 0 && close > open ? text[open..(close + 1)] : null;
    }

    private static bool Recycle(string path)
    {
        // FOF_ALLOWUNDO sends to the Recycle Bin. The checks above make sure Windows keeps it there; should one still fail,
        // FOF_WANTNUKEWARNING makes Windows ask (over this window) before deleting for good, so it never happens silently.
        var operation = new ShFileOpStruct
        {
            Window = OwnerWindow,
            Func = FoDelete,
            From = Path.GetFullPath(path) + "\0\0",
            Flags = FofAllowUndo | FofNoConfirmation | FofWantNukeWarning | FofSilent,
        };
        return SHFileOperation(ref operation) == 0 && !operation.AnyOperationsAborted;
    }

    private const uint FoDelete = 3;
    private const ushort FofSilent = 0x0004;
    private const ushort FofNoConfirmation = 0x0010;
    private const ushort FofAllowUndo = 0x0040;
    private const ushort FofWantNukeWarning = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOpStruct
    {
        public IntPtr Window;
        public uint Func;
        [MarshalAs(UnmanagedType.LPWStr)] public string From;
        [MarshalAs(UnmanagedType.LPWStr)] public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool AnyOperationsAborted;
        public IntPtr NameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? ProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref ShFileOpStruct operation);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathName(string fileName, StringBuilder volumePathName, int bufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string mountPoint, StringBuilder volumeName, int bufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int QueryDosDevice(string deviceName, StringBuilder targetPath, int max);
}
