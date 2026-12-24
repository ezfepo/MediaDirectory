using System.Globalization;

namespace MediaDirectory;

/// <summary>Which page wrote a log.</summary>
internal enum ActivityKind { Sort, NearDuplicates, Compress, Review, SetAside }

/// <summary>
/// One row of a log: <see cref="File"/> (a name for Sort, a path for the others), where it went (<see cref="To"/>: a day
/// folder or side folder for Sort, a path for the others, empty for the Recycle Bin) and the detail (reason or result).
/// <see cref="Path"/> is where the file should be now, when that can be told.
/// </summary>
internal sealed record ActivityEntry(DateTime When, ActivityKind Kind, string LogPath, string File, string To, string Detail,
    long Before = 0, long After = 0)
{
    public string? Path { get; init; }

    public string Name => System.IO.Path.GetFileName(File);
}

/// <summary>Rows of one log written close together: one sort, one compression batch, one review session.</summary>
internal sealed record ActivityRun(ActivityKind Kind, string LogPath, DateTime Start, DateTime End, IReadOnlyList<ActivityEntry> Entries)
{
    /// <summary>The folder the run worked on: the one holding its log.</summary>
    public string Folder => Path.GetDirectoryName(LogPath)!;

    public string KindText => ActivityLog.KindText(Kind);

    public string Summary => ActivityLog.Summarize(this);
}

/// <summary>
/// The Activity log page without its window: reads the logs the other pages leave in each folder (Sort's run log, the
/// near-duplicate move logs, the compression log, the review log) and groups their rows into runs. It only reads.
/// </summary>
internal static class ActivityLog
{
    /// <summary>Rows of one log further apart than this start a new run.</summary>
    public static readonly TimeSpan RunGap = TimeSpan.FromMinutes(10);

    public static string KindText(ActivityKind kind) => kind switch
    {
        ActivityKind.NearDuplicates or ActivityKind.SetAside => "Near duplicates", // the page that wrote it
        _ => kind.ToString(),
    };

    /// <summary>Every run found in the logs under <paramref name="root"/>, the newest first.</summary>
    public static List<ActivityRun> Find(string root, CancellationToken token = default) =>
        FindIn(LibraryIndex.Walk(root, token).Logs, token);

    /// <summary>Every run in these logs (those that are gone are skipped), the newest first.</summary>
    public static List<ActivityRun> FindIn(IEnumerable<string> logs, CancellationToken token = default)
    {
        List<ActivityRun> runs = [];
        foreach (string path in logs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            if (KindOf(path) is { } kind && File.Exists(path))
            {
                runs.AddRange(Group(Read(path, kind)));
            }
        }

        return [.. runs.OrderByDescending(r => r.End).ThenBy(r => r.LogPath, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Which page writes a log, by its file name; null for any other file.</summary>
    public static ActivityKind? KindOf(string path) => System.IO.Path.GetFileName(path).ToLowerInvariant() switch
    {
        var n when n == MediaOrganizer.LogFileName => ActivityKind.Sort,
        var n when n == SimilarFinder.LogFileName => ActivityKind.NearDuplicates,
        var n when n == SetAside.LogFileName => ActivityKind.SetAside,
        var n when n == ReviewFolders.LogFileName => ActivityKind.Review,
        var n when n.StartsWith(System.IO.Path.GetFileNameWithoutExtension(CompressionRun.LogFileName), StringComparison.Ordinal) => ActivityKind.Compress,
        _ => null,
    };

    /// <summary>The rows of one log; rows that cannot be read (no date, cut short) are left out.</summary>
    internal static List<ActivityEntry> Read(string path, ActivityKind kind)
    {
        string[] lines;
        DateTime written;
        try
        {
            lines = File.ReadAllLines(path);
            written = File.GetLastWriteTime(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return []; // in use or gone: shown the next time
        }

        string folder = System.IO.Path.GetDirectoryName(path)!;
        List<ActivityEntry> entries = [];
        foreach (string line in lines.Skip(1)) // the header, in whatever language it was written
        {
            string[] f = CsvField.Split(line);
            ActivityEntry? entry = kind switch
            {
                ActivityKind.Sort when f.Length >= 4 && Date(f[0]) is { } when =>
                    new(when, kind, path, f[1], f[2], f[3]) { Path = SortedPath(folder, f[1], f[2]) },
                ActivityKind.NearDuplicates when f.Length >= 8 =>
                    // This log has no date: its rows count from when it was last written.
                    new(written, kind, path, f[1], f[7], SimilarFinder.IsKeeperRow(f) ? SimilarFinder.KeeperMovedReason : $"smaller copy of {System.IO.Path.GetFileName(f[0])}") { Path = f[7] },
                ActivityKind.Compress when f.Length >= 6 && Date(f[0]) is { } when =>
                    new(when, kind, path, f[1], f[1], f[2], Number(f[3]), Number(f[4])) { Path = f[1] },
                ActivityKind.SetAside when f.Length >= 5 && Date(f[0]) is { } when =>
                    new(when, kind, path, f[1], f[2], f[3]) { Path = f[2] },
                ActivityKind.Review when f.Length >= 4 && Date(f[0]) is { } when =>
                    new(when, kind, path, f[2], f[3], f[1]) { Path = f[3].Length > 0 ? f[3] : null },
                _ => null,
            };
            if (entry is not null)
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    /// <summary>Splits a log's rows into runs where more than <see cref="RunGap"/> passes between two of them.</summary>
    internal static IEnumerable<ActivityRun> Group(IEnumerable<ActivityEntry> entries)
    {
        List<ActivityEntry> current = [];
        foreach (ActivityEntry entry in entries.OrderBy(e => e.When))
        {
            if (current.Count > 0 && entry.When - current[^1].When > RunGap)
            {
                yield return Run(current);
                current = [];
            }

            current.Add(entry);
        }

        if (current.Count > 0)
        {
            yield return Run(current);
        }

        static ActivityRun Run(List<ActivityEntry> rows) => new(rows[0].Kind, rows[0].LogPath, rows[0].When, rows[^1].When, rows);
    }

    /// <summary>One line on what a run did.</summary>
    public static string Summarize(ActivityRun run)
    {
        IReadOnlyList<ActivityEntry> e = run.Entries;
        switch (run.Kind)
        {
            case ActivityKind.Sort:
                {
                    int day = e.Count(x => IsDayFolder(x.To));
                    List<string> parts = [$"{Wording.Plural(e.Count, "file")}"];
                    if (day > 0)
                    {
                        parts.Add($"{day} to day folders");
                    }

                    parts.AddRange(e.Where(x => !IsDayFolder(x.To))
                        .GroupBy(x => x.To, StringComparer.OrdinalIgnoreCase)
                        .OrderByDescending(g => g.Count())
                        .Select(g => g.Key.StartsWith('_') ? $"{g.Count()} to {g.Key}" : $"{g.Count()} {g.Key.Trim('(', ')')}"));
                    return string.Join(", ", parts);
                }

            case ActivityKind.NearDuplicates:
                {
                    int keepers = e.Count(x => x.Detail == SimilarFinder.KeeperMovedReason);
                    int copies = e.Count - keepers;
                    return (copies == 1 ? "1 copy" : $"{copies} copies") +
                        (keepers > 0 ? $" and {Wording.Plural(keepers, "kept file")}" : "") + $" moved to {SimilarFinder.SimilarFolder}";
                }

            case ActivityKind.SetAside:
                return $"{Wording.Plural(e.Count, "file")}: " + string.Join(", ", e
                    .GroupBy(x => Path.GetFileName(Path.GetDirectoryName(x.To)) ?? "", StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(g => g.Count())
                    .Select(g => $"{g.Count()} to {g.Key}"));

            case ActivityKind.Compress:
                {
                    List<ActivityEntry> done = [.. e.Where(x => IsCompressed(x.Detail))];
                    long saved = done.Sum(x => Math.Max(0, x.Before - x.After));
                    int failed = e.Count - done.Count;
                    if (done.Count == 0)
                    {
                        return $"{Wording.Plural(failed, "video")} not done";
                    }

                    string text = $"{Wording.Plural(done.Count, "video")}" + (saved > 0 ? $", {Wording.SizeText(saved)} saved" : "");
                    return failed > 0 ? $"{text}, {failed} not done" : text;
                }

            default:
                {
                    List<string> parts = [.. e.GroupBy(x => x.Detail, StringComparer.OrdinalIgnoreCase)
                    .Select(g => $"{g.Count()} {g.Key}")];
                    return $"{Wording.Plural(e.Count, "file")}: {string.Join(", ", parts)}";
                }
        }
    }

    /// <summary>The runs with a row whose file name holds <paramref name="text"/>, and those rows.</summary>
    public static List<(ActivityRun Run, List<ActivityEntry> Matches)> Search(IEnumerable<ActivityRun> runs, string text)
    {
        text = text.Trim();
        return [.. runs
            .Select(r => (Run: r, Matches: r.Entries.Where(x => x.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList()))
            .Where(m => m.Matches.Count > 0)];
    }

    /// <summary>Where a row says the file went, as the page shows it.</summary>
    public static string WentTo(ActivityEntry entry) => entry.Kind switch
    {
        ActivityKind.Compress => IsCompressed(entry.Detail) ? $"{entry.Detail} ({Wording.SizeText(entry.Before)} → {Wording.SizeText(entry.After)})" : "not done",
        ActivityKind.Review when entry.To.Length == 0 => "Recycle Bin",
        _ => entry.To,
    };

    /// <summary>The detail column: the reason, the failure, or the action.</summary>
    public static string Why(ActivityEntry entry) => entry.Kind switch
    {
        ActivityKind.Compress => IsCompressed(entry.Detail) ? "" : entry.Detail,
        _ => entry.Detail,
    };

    private static bool IsCompressed(string result) =>
        result.Equals("compressed", StringComparison.OrdinalIgnoreCase) || result.Equals("converted to mp4", StringComparison.OrdinalIgnoreCase);

    /// <summary>A day folder (yyyy-MM-dd, or yyyy-MM\yyyy-MM-dd), not a side folder or "(not moved)".</summary>
    private static bool IsDayFolder(string to) =>
        to.Length >= 10 && char.IsAsciiDigit(to[0]) && !to.StartsWith('(') && !to.StartsWith('_');

    private static string? SortedPath(string folder, string name, string to) =>
        to.StartsWith('(') || to.Length == 0 ? System.IO.Path.Combine(folder, name) : System.IO.Path.Combine(folder, to, name);

    private static DateTime? Date(string text) =>
        DateTime.TryParseExact(text.Trim(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime when)
            ? when
            : null;

    private static long Number(string text) =>
        long.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) ? value : 0;
}
