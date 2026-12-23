using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace MediaDirectory;

/// <summary>
/// A file the app set aside: in <see cref="Folder"/> (_review, _memes_and_flyers, _duplicates or _similar) under
/// <see cref="SortedFolder"/>, the folder that was sorted or searched. <see cref="CameFrom"/> is where a near-duplicate
/// copy was before it went to _similar (from its log); <see cref="Reviewed"/> means "Keep here" was chosen for it.
/// </summary>
internal sealed record ReviewItem(string Path, string Folder, string SortedFolder, string Reason, string? CameFrom, bool Reviewed)
{
    public string Name => System.IO.Path.GetFileName(Path);

    public bool IsVideo => VideoCompressor.IsVideo(Path);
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
/// Nothing is ever overwritten, and nothing is deleted where there is no Recycle Bin.
/// </summary>
internal static class ReviewFolders
{
    public const string LogFileName = "_review-log.csv";
    public const string ReviewedListName = "_reviewed.txt";

    /// <summary>The app's side folders whose files can be reviewed, in the order of the page's filters.</summary>
    public static readonly string[] Folders =
        [MediaOrganizer.ReviewFolder, MediaOrganizer.ClassifiedFolder, MediaOrganizer.DuplicatesFolder, SimilarFinder.SimilarFolder];

    /// <summary>Whether a path is on a drive with a Recycle Bin. A seam so tests decide.</summary>
    internal static Func<string, bool> RecycleBinAvailable { get; set; } = HasRecycleBin;

    /// <summary>Sends one file to the Recycle Bin; false when Windows did not. A seam so tests decide.</summary>
    internal static Func<string, bool> SendToRecycleBin { get; set; } = Recycle;

    /// <summary>The files set aside anywhere under <paramref name="root"/>, with why they were and where they came from.</summary>
    public static List<ReviewItem> Find(string root, CancellationToken token = default)
    {
        List<ReviewItem> items = [];
        foreach (string side in SideFolders(root))
        {
            token.ThrowIfCancellationRequested();
            string folder = Path.GetFileName(side);
            string sorted = Path.GetDirectoryName(side)!;
            HashSet<string> reviewed = ReadReviewed(side);
            Dictionary<string, string> reasons = folder == SimilarFinder.SimilarFolder ? [] : SortReasons(sorted, folder);
            Dictionary<string, (string Copy, string Kept)> similar =
                folder == SimilarFinder.SimilarFolder ? SimilarOrigins(sorted) : new(StringComparer.OrdinalIgnoreCase);

            foreach (string file in Directory.EnumerateFiles(side))
            {
                string name = Path.GetFileName(file);
                if (!IsMedia(name))
                {
                    continue; // the lists and logs kept in the folder
                }

                string reason;
                string? cameFrom = null;
                if (similar.TryGetValue(name, out (string Copy, string Kept) origin))
                {
                    cameFrom = origin.Copy;
                    reason = $"smaller copy of {Path.GetFileName(origin.Kept)}";
                }
                else
                {
                    reason = reasons.GetValueOrDefault(name) ?? reasons.GetValueOrDefault(WithoutCopyNumber(name)) ??
                        (folder == SimilarFinder.SimilarFolder ? "smaller copy" : "");
                }

                items.Add(new(file, folder, sorted, reason, cameFrom, reviewed.Contains(name)));
            }
        }

        return [.. items.OrderBy(i => i.Path, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Where "Back to day folder" puts a file: a _similar copy back where it came from; any other into its day folder
    /// under the folder that was sorted, dated as the sort does. Null when a _similar copy's origin is not known.
    /// </summary>
    public static string? BackTarget(ReviewItem item, bool groupByMonth)
    {
        if (item.Folder == SimilarFinder.SimilarFolder)
        {
            return item.CameFrom;
        }

        (DateTime date, _) = MediaOrganizer.GetEarliestDate(item.SortedFolder, FileTimes.Of(item.Path), item.Name,
            MediaMetadata.Read(item.Path).DateTaken);
        string day = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string folder = groupByMonth ? Path.Combine(date.ToString("yyyy-MM", CultureInfo.InvariantCulture), day) : day;
        return Path.Combine(item.SortedFolder, folder, item.Name);
    }

    /// <summary>Moves each file to its <see cref="BackTarget"/>, never over a file that is already there.</summary>
    public static ReviewOutcome MoveBack(string root, IEnumerable<ReviewItem> items, bool groupByMonth,
        CancellationToken token = default, Func<string, StreamWriter>? openLog = null)
    {
        return Run(root, items, token, openLog, item =>
        {
            if (BackTarget(item, groupByMonth) is not { } target)
            {
                return (null, "where it came from is not known (no line in _similar-log.csv)");
            }

            if (File.Exists(target) || Directory.Exists(target))
            {
                return (null, $"a file with that name is already in {Path.GetDirectoryName(target)}");
            }

            return (target, null);
        }, "back");
    }

    /// <summary>Sends each file to the Recycle Bin, only where the drive has one.</summary>
    public static ReviewOutcome MoveToRecycleBin(string root, IEnumerable<ReviewItem> items,
        CancellationToken token = default, Func<string, StreamWriter>? openLog = null) =>
        Run(root, items, token, openLog, item => RecycleBinAvailable(item.Path)
            ? ("", null)
            : (null, "this drive has no Recycle Bin, so it is never deleted from here"), "recycled");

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
            string list = Path.Combine(group.Key, ReviewedListName);
            HashSet<string> names = ReadReviewed(group.Key);
            names.RemoveWhere(n => !File.Exists(Path.Combine(group.Key, n)));
            names.UnionWith(group.Select(i => i.Name));
            try
            {
                File.WriteAllLines(list, names.Order(StringComparer.OrdinalIgnoreCase), new UTF8Encoding(false));
                done.AddRange(group);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                notDone.AddRange(group.Select(i => (i, $"{ReviewedListName} could not be written ({ex.Message})")));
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

    /// <summary>Whether every file can go to the Recycle Bin; otherwise why not, for the page to say.</summary>
    public static string? WhyNoRecycleBin(IEnumerable<ReviewItem> items) =>
        items.FirstOrDefault(i => !RecycleBinAvailable(i.Path)) is { } item
            ? $"{Path.GetPathRoot(item.Path)} has no Recycle Bin, so files there are never deleted from Media Directory. Delete them in Explorer if you are sure."
            : null;

    /// <summary>
    /// Does one action per file in order, writing a log row after each. <paramref name="plan"/> gives the target path (""
    /// for the Recycle Bin) or why not. A move whose row cannot be written is undone and the run stops.
    /// </summary>
    private static ReviewOutcome Run(string root, IEnumerable<ReviewItem> items, CancellationToken token,
        Func<string, StreamWriter>? openLog, Func<ReviewItem, (string? Target, string? WhyNot)> plan, string action)
    {
        List<(ReviewItem, string)> notDone = [];
        List<ReviewItem> done = [];
        MediaOrganizer.CreatedFolders created = new();
        StreamWriter? log = null;
        string? stopped = null;
        try
        {
            foreach (ReviewItem item in items)
            {
                token.ThrowIfCancellationRequested();
                if (!File.Exists(item.Path))
                {
                    notDone.Add((item, "it is not there anymore"));
                    continue;
                }

                (string? target, string? whyNot) = plan(item);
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
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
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
                    DiscardLog(log);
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
        }

        return new(done.Count, notDone, stopped) { DoneItems = done };
    }

    private static string Row(string action, string from, string to) => string.Join(CsvField.Separator,
        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), action, CsvField.Of(from), CsvField.Of(to));

    /// <summary>Opens the log for appending, writing its header when new; an IOException says nothing was done.</summary>
    private static StreamWriter OpenLog(string root)
    {
        string path = Path.Combine(root, LogFileName);
        StreamWriter? writer = null;
        try
        {
            bool isNew = !File.Exists(path) || new FileInfo(path).Length == 0;
            // Unbuffered file, and a writer buffer far longer than a row: each row reaches the file whole, or not at all.
            var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read, bufferSize: 1);
            writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: isNew), bufferSize: 65536);
            if (isNew)
            {
                writer.WriteLine("date;action;file;to");
                writer.Flush();
            }

            return writer;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (writer is not null)
            {
                DiscardLog(writer);
            }

            throw new IOException($"Nothing was done: {LogFileName} cannot be written (is it open in another program?).", ex);
        }
    }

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

    /// <summary>The side folders under the root, at any depth; other folders starting with "_" (_originals) are not entered.</summary>
    private static IEnumerable<string> SideFolders(string root)
    {
        var pending = new Stack<string>([root]);
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        while (pending.Count > 0)
        {
            string current = pending.Pop();
            foreach (string child in Directory.EnumerateDirectories(current, "*", options).Order(StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileName(child);
                if (Folders.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    yield return child;
                }
                else if (!name.StartsWith('_'))
                {
                    pending.Push(child);
                }
            }
        }
    }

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

    /// <summary>File name → reason, from the sort's run log in the sorted folder, for files sent to <paramref name="folder"/>.</summary>
    private static Dictionary<string, string> SortReasons(string sortedFolder, string folder)
    {
        Dictionary<string, string> reasons = new(StringComparer.OrdinalIgnoreCase);
        foreach (string[] row in ReadRows(Path.Combine(sortedFolder, MediaOrganizer.LogFileName)))
        {
            if (row.Length >= 4 && string.Equals(row[2], folder, StringComparison.OrdinalIgnoreCase))
            {
                reasons[row[1]] = row[3]; // the latest run wins
            }
        }

        return reasons;
    }

    /// <summary>
    /// Where each copy in _similar came from, by its name there, from the near-duplicate move log next to it (by name, as the
    /// log may spell the folder another way, such as a short 8.3 name; the latest row for a name wins).
    /// </summary>
    private static Dictionary<string, (string Copy, string Kept)> SimilarOrigins(string searchedFolder)
    {
        Dictionary<string, (string, string)> origins = new(StringComparer.OrdinalIgnoreCase);
        foreach (string[] row in ReadRows(Path.Combine(searchedFolder, SimilarFinder.LogFileName)))
        {
            if (row.Length >= 8)
            {
                origins[Path.GetFileName(row[7])] = (row[1], row[0]);
            }
        }

        return origins;
    }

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

    private static bool HasRecycleBin(string path)
    {
        try
        {
            string? drive = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(drive) || drive.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(drive).DriveType != DriveType.Fixed)
            {
                return false; // network shares and removable drives: Windows would delete for good
            }

            var info = new ShQueryRbInfo { Size = Marshal.SizeOf<ShQueryRbInfo>() };
            return SHQueryRecycleBin(drive, ref info) == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static bool Recycle(string path)
    {
        // FOF_ALLOWUNDO sends to the Recycle Bin; FOF_WANTNUKEWARNING makes Windows ask before deleting for good a file
        // that does not fit in it, so that never happens silently.
        var operation = new ShFileOpStruct
        {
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

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct ShQueryRbInfo
    {
        public int Size;
        public long SizeInBytes;
        public long NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref ShFileOpStruct operation);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string rootPath, ref ShQueryRbInfo info);
}
