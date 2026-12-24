using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MediaDirectory;

internal sealed record OrganizeOptions(
    string Directory,
    string? LibraryDirectory,
    bool DetectDuplicates,
    bool FlagSuspicious,
    bool UseClassifier,
    bool GroupByMonth = false,
    bool DryRun = false);

internal sealed class OrganizeSummary
{
    /// <summary>Supported files found directly in the folder.</summary>
    public int Total { get; set; }
    public int Dated { get; set; }
    /// <summary>Distinct day folders the dated files went to.</summary>
    public int DayFolders { get; set; }
    public int Duplicates { get; set; }
    public int Review { get; set; }
    public int Classified { get; set; }
    public int LeftInPlace { get; set; }
    public int Failed { get; set; }
    public int LibraryFiles { get; set; }
    public bool ClassifierUnavailable { get; set; }
    /// <summary>There were WhatsApp videos, and their shape and text could not be looked at because ffmpeg is missing.</summary>
    public bool VideosNotChecked { get; set; }
    /// <summary>Why the library hash cache could not be saved (null when it was); the moves are done either way.</summary>
    public string? CacheNotSaved { get; set; }
    /// <summary>Why the run stopped early because its log could not be written (null when it did not).</summary>
    public string? LogFailed { get; set; }
    /// <summary>The run was cancelled; the files not reached yet are where they were.</summary>
    public bool Cancelled { get; set; }

    /// <summary>Files that got a decision (moved, left in place or failed).</summary>
    public int Processed => Dated + Duplicates + Review + Classified + LeftInPlace + Failed;

    /// <summary>Every decision, in order (in a preview, where each file would go).</summary>
    public List<SortMove> Moves { get; private set; } = [];

    /// <summary>The counts alone, for progress reports (the list of moves keeps growing on another thread).</summary>
    public OrganizeSummary Copy()
    {
        var copy = (OrganizeSummary)MemberwiseClone();
        copy.Moves = [];
        return copy;
    }
}

/// <summary>
/// The timestamps that can date a file, read when the folder is listed. The last-access time is not one of them: any
/// program that opens the file (this one hashing it, a preview, a viewer, an antivirus) sets it to "now".
/// </summary>
internal sealed record FileTimes(DateTime Created, DateTime Written)
{
    public static FileTimes Of(string path) => new(File.GetCreationTime(path), File.GetLastWriteTime(path));
}

internal enum SortStage { Indexing, PreparingClassifier, Sorting }

/// <summary>Where one file went.</summary>
internal enum SortDestination { DayFolder, Duplicates, Classified, Review, LeftInPlace, Failed }

internal sealed record SortMove(string FileName, string Destination, SortDestination Kind, string Reason = "");

/// <summary>
/// One step of a run: <paramref name="Done"/> files of <paramref name="Total"/> have a decision, <paramref name="CurrentFile"/>
/// is being looked at (null on the last report), <paramref name="Counts"/> is a copy of the totals so far.
/// </summary>
internal sealed record SortProgress(SortStage Stage, int Done, int Total, string? CurrentFile, SortMove? LastMove, OrganizeSummary Counts);

/// <summary>
/// Non-UI pipeline. For every supported file directly inside the selected folder, in order:
/// 1. exact duplicate (of the library or of an earlier file in the batch) → <see cref="DuplicatesFolder"/>
/// 2. fine classifier says flyer/meme, or a faceless phone-screen shape   → <see cref="ClassifiedFolder"/>
///    (also WhatsApp's own promotion videos, see <see cref="VideoClassifier"/>)
/// 3. simple heuristics flag it (WhatsApp, screenshot, no EXIF...)        → <see cref="ReviewFolder"/>
/// 4. otherwise                                                           → yyyy-MM-dd folder (earliest date wins)
/// Nothing is ever deleted; every decision is appended to <see cref="LogFileName"/>.
/// </summary>
internal static partial class MediaOrganizer
{
    public const string DuplicatesFolder = "_duplicates";
    public const string ReviewFolder = "_review";
    public const string ClassifiedFolder = "_memes_and_flyers";
    public const string LogFileName = "_mediadirectory-log.csv";
    private const string NotMoved = "(not moved)";
    private const string Error = "(error)";

    private static readonly string[] SupportedExtensions =
    [
        ".3gp", ".mp4", ".mov", ".png", ".jpg", ".jpeg", ".heic", ".webp", ".gif", ".dng"
    ];

    /// <summary>Camera RAW files: only dated (and checked for duplicates), never classified or flagged.</summary>
    private static readonly string[] RawExtensions = [".dng"];

    private static readonly DateTime MinimumValidDate = new(2000, 1, 1);

    private static readonly string[] VideoExtensions = [".3gp", ".mp4", ".mov"];

    private static readonly string[] NotClassifiableExtensions = [".3gp", ".mp4", ".mov", ".gif", ".dng"];

    /// <summary>A photo or video this app handles; the compressor's temporary output is not one.</summary>
    public static bool IsSupported(string fileName) =>
        SupportedExtensions.Contains(Path.GetExtension(fileName).ToLowerInvariant()) && !VideoCompressor.IsTemporary(fileName);

    /// <summary>Whether the classifier can look at this file: a picture, not a RAW file, an animation or a video.</summary>
    internal static bool IsClassifiable(string fileName) =>
        IsSupported(fileName) && !NotClassifiableExtensions.Contains(Path.GetExtension(fileName).ToLowerInvariant());

    internal static bool IsVideo(string fileName) => VideoExtensions.Contains(Path.GetExtension(fileName).ToLowerInvariant());

    /// <summary>The same run as <see cref="SortAsync"/>, reporting plain messages (used by the headless mode).</summary>
    public static Task<OrganizeSummary> RunAsync(OrganizeOptions options, IProgress<string>? progress) =>
        SortAsync(options, progress is null ? null : new MessageProgress(progress));

    /// <summary>
    /// Sorts the folder; with <see cref="OrganizeOptions.DryRun"/> it only decides: nothing is moved, no folder is created
    /// and no log is written, and the library hash cache is not saved either (a preview writes nothing). Cancelling stops before the next file: the file being handled is finished, the files already
    /// moved stay where they went (and are in the log), and the summary comes back with <see cref="OrganizeSummary.Cancelled"/>.
    /// If a row of the log cannot be written, that file is moved back and the run stops with <see cref="OrganizeSummary.LogFailed"/>.
    /// </summary>
    /// <param name="openLog">Opens the run log for a folder; tests pass a log that fails. Defaults to the real file.</param>
    public static async Task<OrganizeSummary> SortAsync(OrganizeOptions options, IProgress<SortProgress>? progress,
        CancellationToken token = default, Func<string, StreamWriter>? openLog = null)
    {
        var summary = new OrganizeSummary();
        string root = Path.GetFullPath(options.Directory);
        string[] files = System.IO.Directory.GetFiles(root).Where(f => IsSupported(f)).ToArray();
        FileTimes[] times = [.. files.Select(FileTimes.Of)];
        summary.Total = files.Length;

        HashCache? cache = null;
        DuplicateFinder? duplicates = null;
        if (options.DetectDuplicates)
        {
            progress?.Report(new SortProgress(SortStage.Indexing, 0, files.Length, null, null, summary.Copy()));
            cache = HashCache.Load(options.LibraryDirectory);
            try
            {
                duplicates = DuplicateFinder.Create(options.LibraryDirectory, files, cache, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                summary.Cancelled = true;
                return summary;
            }

            summary.LibraryFiles = duplicates.LibraryFileCount;
        }

        ContentClassifier? classifier = null;
        if (options.UseClassifier && !token.IsCancellationRequested)
        {
            progress?.Report(new SortProgress(SortStage.PreparingClassifier, 0, files.Length, null, null, summary.Copy()));
            classifier = await ContentClassifier.TryCreateAsync();
            summary.ClassifierUnavailable = classifier is null;
            summary.VideosNotChecked = files.Any(f => IsVideo(f) && VideoClassifier.NeedsReading(Path.GetFileName(f))) &&
                !NearDuplicateSearch.VideoToolAvailable();
        }

        if (token.IsCancellationRequested)
        {
            summary.Cancelled = true;
            return summary; // nothing moved yet: no log
        }

        StreamWriter? log = null;
        var created = new CreatedFolders();
        var dayFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        SortMove? lastMove = null;
        try
        {
            for (int i = 0; i < files.Length; i++)
            {
                if (token.IsCancellationRequested)
                {
                    summary.Cancelled = true;
                    break;
                }

                string filePath = files[i];
                string fileName = Path.GetFileName(filePath);
                progress?.Report(new SortProgress(SortStage.Sorting, i, files.Length, fileName, lastMove, summary.Copy()));

                // Opened right before the first file: a run cancelled before it leaves no log, and one that cannot
                // write its log moves nothing.
                if (!options.DryRun)
                {
                    log ??= openLog is null ? await OpenLogAsync(root) : openLog(root);
                }

                string destination;
                string reason;
                string? movedTo;
                try
                {
                    (destination, reason, movedTo) = await ProcessFileAsync(root, filePath, times[i], options, duplicates, classifier, summary, created);
                }
                catch (Exception ex)
                {
                    summary.Failed++;
                    (destination, reason, movedTo) = (Error, ex.Message, null);
                }

                SortDestination kind = KindOf(destination);
                bool newDayFolder = kind == SortDestination.DayFolder && dayFolders.Add(destination);
                summary.DayFolders = dayFolders.Count;
                lastMove = new SortMove(fileName, destination, kind, reason);
                summary.Moves.Add(lastMove);
                if (log is null)
                {
                    continue;
                }

                try
                {
                    await log.WriteLineAsync(string.Join(CsvField.Separator,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                        CsvField.Of(fileName), CsvField.Of(destination), CsvField.Text(reason)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Every move must be in the log: put this file back and stop, keeping the result of the others.
                    string? stuck = movedTo is null ? null : MoveBack(movedTo, filePath);
                    if (stuck is null)
                    {
                        // The file is where it was: the result shows only what the log has.
                        Uncount(summary, kind);
                        summary.Moves.RemoveAt(summary.Moves.Count - 1);
                        lastMove = summary.Moves.LastOrDefault();
                        if (newDayFolder)
                        {
                            dayFolders.Remove(destination);
                            summary.DayFolders = dayFolders.Count;
                        }

                        if (movedTo is not null)
                        {
                            created.RemoveIfEmpty(Path.GetDirectoryName(movedTo)!); // only folders this run made
                        }
                    }

                    summary.LogFailed = stuck is null
                        ? $"The run log could not be written ({ex.Message}), so the sort stopped; {fileName} was left where it was."
                        : $"The run log could not be written ({ex.Message}), so the sort stopped; {fileName} could not be put back and is at {stuck}.";
                    break;
                }
            }
        }
        finally
        {
            await CloseLogAsync(log);
            if (!options.DryRun)
            {
                SaveCache(cache, summary);
            }
        }

        progress?.Report(new SortProgress(SortStage.Sorting, summary.Processed, files.Length, null, lastMove, summary.Copy()));
        return summary;
    }

    /// <summary>Opens the run log for appending, each row written to disk at once; a new log gets its header.</summary>
    private static async Task<StreamWriter> OpenLogAsync(string root)
    {
        string path = Path.Combine(root, LogFileName);
        bool isNew = !File.Exists(path) || new FileInfo(path).Length == 0;
        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read, bufferSize: 1);
        // A buffer far longer than any row: each row reaches the file in one write, never half of it.
        var log = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: isNew), bufferSize: 65536)
        {
            AutoFlush = true, // each move is on disk at once: a shutdown or a killed process loses no row
        };
        try
        {
            if (isNew)
            {
                await log.WriteLineAsync("date;file;destination;reason");
            }

            return log;
        }
        catch
        {
            await CloseLogAsync(log);
            throw;
        }
    }

    private static async Task CloseLogAsync(StreamWriter? log)
    {
        try
        {
            if (log is not null)
            {
                await log.DisposeAsync();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A row that failed was already handled; the error that stopped the run is the one that counts.
        }
    }

    /// <summary>Moves a file back where it was; returns null when it is back, or where it stays when it cannot be.</summary>
    private static string? MoveBack(string movedTo, string original)
    {
        try
        {
            File.Move(movedTo, original);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return movedTo;
        }
    }

    private static void Uncount(OrganizeSummary summary, SortDestination kind)
    {
        switch (kind)
        {
            case SortDestination.DayFolder: summary.Dated--; break;
            case SortDestination.Duplicates: summary.Duplicates--; break;
            case SortDestination.Classified: summary.Classified--; break;
            case SortDestination.Review: summary.Review--; break;
            case SortDestination.LeftInPlace: summary.LeftInPlace--; break;
            case SortDestination.Failed: summary.Failed--; break;
        }
    }

    /// <summary>
    /// The folders a run created. When a move fails or is undone, the ones it left empty are removed again; a folder that
    /// was there before the run is never touched, even when it is empty.
    /// </summary>
    internal sealed class CreatedFolders
    {
        private readonly HashSet<string> _created = new(StringComparer.OrdinalIgnoreCase);

        public void Create(string folder)
        {
            List<string> missing = [];
            for (string? current = Path.GetFullPath(folder);
                 current is not null && !System.IO.Directory.Exists(current);
                 current = Path.GetDirectoryName(current))
            {
                missing.Add(Path.TrimEndingDirectorySeparator(current));
            }

            System.IO.Directory.CreateDirectory(folder);
            _created.UnionWith(missing);
        }

        /// <summary>Deletes <paramref name="folder"/> and its parents while they are empty and this run created them.</summary>
        public void RemoveIfEmpty(string folder)
        {
            for (string? current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
                 current is not null && _created.Contains(current);
                 current = Path.GetDirectoryName(current))
            {
                try
                {
                    if (System.IO.Directory.EnumerateFileSystemEntries(current).Any())
                    {
                        return;
                    }

                    System.IO.Directory.Delete(current); // not recursive: never anything with content
                    _created.Remove(current);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return;
                }
            }
        }

        /// <summary>Moves a file into a folder (created if needed); if the move fails, a folder made for it goes again.</summary>
        public void MoveInto(string filePath, string destination)
        {
            string folder = Path.GetDirectoryName(destination)!;
            Create(folder);
            try
            {
                File.Move(filePath, destination); // never overwrites
            }
            catch
            {
                RemoveIfEmpty(folder);
                throw;
            }
        }
    }

    /// <summary>
    /// Saves the hash cache after a sort. It only speeds up the next run, so a failure (read-only library, file locked by
    /// another run) is noted in the summary instead of hiding the result of the moves that were made.
    /// </summary>
    private static void SaveCache(HashCache? cache, OrganizeSummary summary)
    {
        try
        {
            cache?.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            summary.CacheNotSaved = ex.Message;
        }
    }

    private static SortDestination KindOf(string destination) => destination switch
    {
        DuplicatesFolder => SortDestination.Duplicates,
        ClassifiedFolder => SortDestination.Classified,
        ReviewFolder => SortDestination.Review,
        NotMoved => SortDestination.LeftInPlace,
        Error => SortDestination.Failed,
        _ => SortDestination.DayFolder,
    };

    /// <summary>Turns the steps into the messages the headless mode writes.</summary>
    private sealed class MessageProgress(IProgress<string> messages) : IProgress<SortProgress>
    {
        public void Report(SortProgress value)
        {
            string? message = value switch
            {
                { Stage: SortStage.Indexing } => "Indexing the library to find duplicates...",
                { Stage: SortStage.PreparingClassifier } => "Preparing the classifier (faces + text)...",
                { CurrentFile: { } file } => $"Processing {value.Done + 1} of {value.Total}: {file}",
                _ => null,
            };

            if (message is not null)
            {
                messages.Report(message);
            }
        }
    }

    /// <summary>
    /// Why the classifier sends a picture to <see cref="ClassifiedFolder"/>, or null when it does not. Kept apart from the
    /// WinRT classifier so the rule can be tested with made-up results.
    /// </summary>
    internal static string? ClassifiedReason(ClassifierResult? classification, MediaMetadata metadata) => classification switch
    {
        // Text rules are for WhatsApp/downloaded images: in camera photos, signs and posters
        // in the scene fool OCR, so photos with camera EXIF never go out by text.
        { IsFlyerOrMeme: true } when !metadata.HasCameraInfo => $"classifier: {classification}",
        // Only landscape screen shapes: portrait ones go to review (cropped real photos look like that too).
        { FaceCount: 0 } when SuspicionRules.LooksLikeScreenshot(metadata) && !SuspicionRules.IsPortrait(metadata) =>
            $"screenshot shape ({metadata.Width}x{metadata.Height}), {classification}",
        _ => null,
    };

    /// <summary>
    /// Changes the review reasons with what the classifier saw (null when it did not run): faces outweigh weak signals;
    /// a faceless portrait screen shape, or some text without faces and without camera EXIF, is a reason of its own.
    /// </summary>
    internal static void AdjustForClassifier(List<SuspicionReason> reasons, ClassifierResult? classification, MediaMetadata metadata)
    {
        if (classification is { FaceCount: > 0 })
        {
            reasons.RemoveAll(r => r.WeakSignal);
        }

        if (classification is { FaceCount: 0 } &&
            SuspicionRules.IsPortrait(metadata) && SuspicionRules.LooksLikeScreenshot(metadata))
        {
            reasons.Add(new($"portrait screenshot shape ({metadata.Width}x{metadata.Height})", WeakSignal: false));
        }

        if (classification is { IsInTextGreyZone: true } && !metadata.HasCameraInfo)
        {
            reasons.Add(new($"some text and no faces ({classification.TextCharacters} characters)", WeakSignal: false));
        }
    }

    /// <summary>Decides where one file goes and moves it there (unless previewing); MovedTo is where it now is, if it moved.</summary>
    private static async Task<(string Destination, string Reason, string? MovedTo)> ProcessFileAsync(
        string root, string filePath, FileTimes times, OrganizeOptions options,
        DuplicateFinder? duplicates, ContentClassifier? classifier, OrganizeSummary summary, CreatedFolders created)
    {
        string fileName = Path.GetFileName(filePath);
        string extension = Path.GetExtension(fileName).ToLowerInvariant();
        bool isVideo = IsVideo(fileName);

        // 1. Exact duplicates.
        if (duplicates?.FindDuplicate(filePath) is { } original)
        {
            string moved = MoveToFolder(filePath, Path.Combine(root, DuplicatesFolder), options.DryRun, created);
            summary.Duplicates++;
            return (DuplicatesFolder, $"exact duplicate of {original}", options.DryRun ? null : moved);
        }

        MediaMetadata metadata = MediaMetadata.Read(filePath);

        // 2. Fine classifier (images only), plus phone-screen-shaped images without faces.
        ClassifierResult? classification = null;
        if (classifier is not null && !NotClassifiableExtensions.Contains(extension))
        {
            classification = await classifier.AnalyzeAsync(filePath);
            if (ClassifiedReason(classification, metadata) is { } classifiedReason)
            {
                string moved = MoveToFolder(filePath, Path.Combine(root, ClassifiedFolder), options.DryRun, created);
                Relocate(duplicates, filePath, moved, options.DryRun);
                summary.Classified++;
                return (ClassifiedFolder, classifiedReason, options.DryRun ? null : moved);
            }
        }

        // The videos that came by WhatsApp: its own promotions go here, those with text are doubtful (step 3).
        VideoContent? video = null;
        if (options.UseClassifier && isVideo && VideoClassifier.IsFromWhatsApp(fileName))
        {
            string? promotion = VideoClassifier.PromotionReason(fileName, null); // by its name, without reading it
            if (promotion is null && classifier is not null && !summary.VideosNotChecked)
            {
                video = await VideoClassifier.ReadAsync(filePath, options.FlagSuspicious ? classifier.CountTextAsync : null);
                promotion = VideoClassifier.PromotionReason(fileName, video);
            }

            if (promotion is not null)
            {
                string moved = MoveToFolder(filePath, Path.Combine(root, ClassifiedFolder), options.DryRun, created);
                Relocate(duplicates, filePath, moved, options.DryRun);
                summary.Classified++;
                return (ClassifiedFolder, promotion, options.DryRun ? null : moved);
            }
        }

        // 3. Simple heuristics. Faces found by the classifier outweigh weak signals.
        if (options.FlagSuspicious && !RawExtensions.Contains(extension))
        {
            List<SuspicionReason> reasons = SuspicionRules.GetReasons(fileName, isVideo, metadata);
            AdjustForClassifier(reasons, classification, metadata);
            if (VideoClassifier.ReviewReason(fileName, video) is { } textReason)
            {
                reasons.Add(new(textReason, WeakSignal: false));
            }

            if (reasons.Count > 0)
            {
                string moved = MoveToFolder(filePath, Path.Combine(root, ReviewFolder), options.DryRun, created);
                Relocate(duplicates, filePath, moved, options.DryRun);
                summary.Review++;
                return (ReviewFolder, string.Join(", ", reasons.Select(r => r.Text)), options.DryRun ? null : moved);
            }
        }

        // 4. Date folder (original behavior).
        (DateTime date, string? dateNote) = GetEarliestDate(root, times, fileName, metadata.DateTaken);
        string dayFolder = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string dateFolder = options.GroupByMonth
            ? Path.Combine(date.ToString("yyyy-MM", CultureInfo.InvariantCulture), dayFolder)
            : dayFolder;
        string targetDirectory = Path.Combine(root, dateFolder);
        string destinationPath = Path.Combine(targetDirectory, fileName);
        if (File.Exists(destinationPath))
        {
            summary.LeftInPlace++;
            return (NotMoved, $"a file with that name already exists in {dateFolder}", null);
        }

        if (!options.DryRun)
        {
            created.MoveInto(filePath, destinationPath);
            duplicates?.Relocate(filePath, destinationPath);
        }

        summary.Dated++;
        string reason = dateNote ?? "earliest date";
        return (dateFolder, classification is not null ? $"{reason}, {classification}" : reason, options.DryRun ? null : destinationPath);
    }

    /// <summary>
    /// Moves a file into a folder, adding " (2)", " (3)"... instead of overwriting, and returns where it went. In a
    /// preview (<paramref name="dryRun"/>) nothing is created or moved: only the path it would get comes back.
    /// </summary>
    private static string MoveToFolder(string filePath, string folder, bool dryRun, CreatedFolders created)
    {
        string name = Path.GetFileNameWithoutExtension(filePath);
        string extension = Path.GetExtension(filePath);
        string destination = Path.Combine(folder, Path.GetFileName(filePath));

        for (int n = 2; File.Exists(destination); n++)
        {
            destination = Path.Combine(folder, $"{name} ({n}){extension}");
        }

        if (!dryRun)
        {
            created.MoveInto(filePath, destination);
        }

        return destination;
    }

    private static void Relocate(DuplicateFinder? duplicates, string from, string to, bool dryRun)
    {
        if (!dryRun)
        {
            duplicates?.Relocate(from, to);
        }
    }

    /// <summary>The decisions of a run (usually a preview) as CSV, written like the run log.</summary>
    public static string MovesCsv(IEnumerable<SortMove> moves)
    {
        var text = new StringBuilder("file;destination;reason").AppendLine();
        foreach (SortMove move in moves)
        {
            text.AppendLine(string.Join(CsvField.Separator, CsvField.Of(move.FileName), CsvField.Of(move.Destination), CsvField.Text(move.Reason)));
        }

        return text.ToString();
    }

    // Earliest of file timestamps, EXIF date and WhatsApp-style filename date. Intentional: any single
    // signal can be wrong on its own (see CLAUDE.md). Dates before 2000 are ignored (blank 1980 file
    // times, unset camera clocks). When the processed folder is a year folder (e.g. C:\Photos\2025),
    // the earliest date inside that year wins over older ones outside it, if there is one.
    internal static (DateTime Date, string? Note) GetEarliestDate(string root, FileTimes times, string fileName, DateTime? exifDate)
    {
        List<(DateTime Date, string Source)> candidates =
        [
            (times.Created, "creation time"),
            (times.Written, "last write time"),
        ];

        if (exifDate.HasValue)
        {
            candidates.Add((exifDate.Value, "EXIF"));
        }

        if (TryGetWhatsappDate(fileName) is { } whatsappDate)
        {
            candidates.Add((whatsappDate, "file name"));
        }

        var valid = candidates.Where(c => c.Date >= MinimumValidDate && c.Date <= DateTime.Now.AddDays(1)).ToList();
        if (valid.Count == 0)
        {
            return (DateTime.Today, "no valid date (used today)");
        }

        var earliest = valid.MinBy(c => c.Date);
        if (int.TryParse(Path.GetFileName(Path.TrimEndingDirectorySeparator(root)), out int folderYear) &&
            folderYear is >= 2000 and <= 2100 &&
            earliest.Date.Year != folderYear &&
            valid.Where(c => c.Date.Year == folderYear).ToList() is { Count: > 0 } inYear)
        {
            var chosen = inYear.MinBy(c => c.Date);
            return (chosen.Date, $"date outside the folder's year ({earliest.Source} {earliest.Date:yyyy-MM-dd}), used {chosen.Source}");
        }

        return (earliest.Date, null);
    }

    private static DateTime? TryGetWhatsappDate(string fileName)
    {
        string? digits = null;
        if ((fileName.StartsWith("IMG-", StringComparison.Ordinal) ||
             fileName.StartsWith("VID_", StringComparison.Ordinal) ||
             fileName.StartsWith("VID-", StringComparison.Ordinal)) && fileName.Length >= 12)
        {
            digits = fileName.Substring(4, 8);
        }
        else if (WhatsAppDateInName().Match(fileName) is { Success: true } match)
        {
            // Any "yyyyMMdd-WA" in the name, e.g. "null-20240512-WA0003.mp4".
            digits = match.Groups[1].Value;
        }

        return digits is not null &&
               DateTime.TryParseExact(digits, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed) &&
               parsed.Year >= 2000 && parsed <= DateTime.Today
            ? parsed
            : null;
    }

    [GeneratedRegex(@"(?<!\d)(\d{8})-WA\d", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WhatsAppDateInName();
}
