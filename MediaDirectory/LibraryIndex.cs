using System.Text.Json;

namespace MediaDirectory;

/// <summary>
/// Where the app's own folders and logs are under a folder: the side folders Review folders lists (_review,
/// _memes_and_flyers, _duplicates, _similar) and the logs Activity log reads. <see cref="Taken"/> is when the folders
/// were last walked.
/// </summary>
internal sealed record FolderIndex(string Root, DateTime Taken, IReadOnlyList<string> SideFolders, IReadOnlyList<string> Logs);

/// <summary>
/// Walks a folder tree once for both pages, and remembers the result (in memory and in
/// <c>%LocalAppData%\MediaDirectory\folder-index.json</c>), so a page can show what was there last time at once and walk
/// again in the background. A big library takes seconds to walk; the few folders found are read in a moment. Only paths
/// are kept: the pages always read the folders and logs themselves, and act only on what they read.
/// </summary>
internal static class LibraryIndex
{
    private static readonly Dictionary<string, FolderIndex> Memory = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lock Gate = new();

    /// <summary>The file the indexes are kept in. Tests point it elsewhere.</summary>
    internal static string CachePath { get; set; } = Path.Combine(AppSettings.Folder, "folder-index.json");

    /// <summary>The log file names Activity log reads, in any folder.</summary>
    public static readonly string[] LogNames =
    [
        MediaOrganizer.LogFileName,
        SimilarFinder.LogFileName,
        SetAside.LogFileName,
        CompressionRun.LogFileName,
        Path.GetFileNameWithoutExtension(CompressionRun.LogFileName) + " (2).csv",
        ReviewFolders.LogFileName,
    ];

    /// <summary>
    /// Walks <paramref name="root"/>: side folders at any depth, and logs in any folder that does not start with "_".
    /// Other "_" folders (_originals), junctions, links and mounted folders are not entered.
    /// </summary>
    public static FolderIndex Walk(string root, CancellationToken token = default)
    {
        List<string> sides = [];
        List<string> logs = [];
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
        };
        var pending = new Stack<string>([root]);
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            string current = pending.Pop();
            foreach (string name in LogNames)
            {
                string path = Path.Combine(current, name);
                if (File.Exists(path))
                {
                    logs.Add(path);
                }
            }

            foreach (string child in Directory.EnumerateDirectories(current, "*", options))
            {
                string name = Path.GetFileName(child);
                if (ReviewFolders.Folders.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    sides.Add(child);
                }
                else if (!name.StartsWith('_'))
                {
                    pending.Push(child);
                }
            }
        }

        sides.Sort(StringComparer.OrdinalIgnoreCase);
        logs.Sort(StringComparer.OrdinalIgnoreCase);
        return new(root, DateTime.Now, sides, logs);
    }

    /// <summary>What was found the last time <paramref name="root"/> was walked, from this run or an earlier one; null if never.</summary>
    public static FolderIndex? Known(string root)
    {
        lock (Gate)
        {
            if (Memory.TryGetValue(Key(root), out FolderIndex? known))
            {
                return known;
            }

            foreach (FolderIndex index in ReadCache())
            {
                Memory.TryAdd(Key(index.Root), index);
            }

            return Memory.GetValueOrDefault(Key(root));
        }
    }

    /// <summary>Walks <paramref name="root"/> again and remembers the result.</summary>
    public static FolderIndex Refresh(string root, CancellationToken token = default)
    {
        FolderIndex index = Walk(root, token);
        lock (Gate)
        {
            Memory[Key(root)] = index;
            WriteCache([.. Memory.Values]);
        }

        return index;
    }

    /// <summary>Forgets every index kept in memory (tests).</summary>
    internal static void Forget()
    {
        lock (Gate)
        {
            Memory.Clear();
        }
    }

    private static string Key(string root) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    private static List<FolderIndex> ReadCache()
    {
        try
        {
            return File.Exists(CachePath)
                ? JsonSerializer.Deserialize<List<FolderIndex>>(File.ReadAllText(CachePath)) ?? []
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return []; // walked again: the cache only saves time
        }
    }

    private static void WriteCache(List<FolderIndex> indexes)
    {
        string temporary = CachePath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(indexes.OrderByDescending(i => i.Taken).Take(20).ToList()));
            File.Move(temporary, CachePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
