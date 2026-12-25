using System.Globalization;

namespace MediaDirectory;

/// <summary>
/// Moves files found in a sorted library to a side folder (<c>_duplicates</c>, <c>_memes_and_flyers</c>, <c>_review</c>) under the
/// folder searched, and writes where each was to <see cref="LogFileName"/>, so Review folders can put them back exactly there.
/// Nothing is ever deleted or overwritten.
/// </summary>
internal static class SetAside
{
    public const string LogFileName = "_library-log.csv";

    /// <summary>
    /// Moves the files in order. One that is gone, changed since the search or in a reviewed day folder stays, and so does an
    /// exact copy whose kept file is gone or changed. The log is opened right before the first move: if it cannot be written
    /// nothing moves, and a row that fails moves its file back and stops; both throw an <see cref="IOException"/>.
    /// </summary>
    /// <param name="movedFiles">Filled with the files that were moved, also when it stops halfway.</param>
    /// <param name="openLog">Opens the log for a root; tests pass one that fails.</param>
    public static (int Moved, int Failed) Move(string root, IEnumerable<FoundFile> files, IProgress<string>? progress,
        ICollection<FoundFile>? movedFiles = null, Func<string, StreamWriter>? openLog = null)
    {
        root = Path.GetFullPath(root);
        StreamWriter? log = null;
        int moved = 0;
        int failed = 0;
        try
        {
            foreach (FoundFile file in files)
            {
                if (!IsAsFound(file.Path, file.Size, file.Ticks) || SimilarityRules.IsInReviewedFolder(file.Path) ||
                    (file.Kind == FindKind.ExactCopies && !KeptIsThere(file)))
                {
                    failed++;
                    continue;
                }

                log ??= (openLog ?? OpenLog)(root);
                string destination;
                try
                {
                    destination = SimilarFinder.MoveToSimilarFolder(file.Path, Path.Combine(root, LibrarySearch.FolderOf(file.Kind)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed++; // locked or no permission: it stays where it is
                    continue;
                }

                StreamWriter opened = log;
                log = null; // closed already if the row fails
                MoveLog.WriteOrUndo(opened, Row(file, destination), file.Path, destination, LogFileName);
                log = opened;
                moved++;
                movedFiles?.Add(file);
                progress?.Report($"Moved {moved}");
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

        return (moved, failed);
    }

    private static bool KeptIsThere(FoundFile copy) =>
        copy.Kept is { } kept && !kept.Path.Equals(copy.Path, StringComparison.OrdinalIgnoreCase) && IsAsFound(kept.Path, kept.Size, kept.Ticks);

    private static bool IsAsFound(string path, long size, long ticks)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length == size && info.LastWriteTimeUtc.Ticks == ticks;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string Row(FoundFile file, string destination) => string.Join(CsvField.Separator,
        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), CsvField.Of(file.Path), CsvField.Of(destination),
        CsvField.Text(file.Reason), CsvField.Of(file.Kept?.Path ?? ""));

    private static StreamWriter OpenLog(string root) =>
        MoveLog.Open(Path.Combine(root, LogFileName), "date;file;moved_to;reason;copy_of", "Nothing was moved");
}
