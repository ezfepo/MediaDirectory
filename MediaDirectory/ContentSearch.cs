using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;

namespace MediaDirectory;

/// <summary>Reads faces and text in pictures (<see cref="ContentClassifier"/>); tests pass their own.</summary>
internal interface IContentReader
{
    Task<ClassifierResult?> AnalyzeAsync(string filePath);

    Task<int?> CountTextAsync(byte[] picture);
}

/// <summary>What was read in a file, remembered so that a later search does not read it again.</summary>
/// <param name="Camera">It has a camera's make or model; its faces and text were not looked at.</param>
internal sealed record FileContent(bool Camera, int Faces, int TextCharacters, int Width, int Height);

internal sealed record ContentResult(IReadOnlyList<FoundFile> Found, int Scanned, int Unreadable)
{
    public bool Stopped { get; init; }
    public bool ClassifierUnavailable { get; init; }
    public bool VideosNotChecked { get; init; }
}

/// <summary>
/// Memes, flyers and doubtful files in a sorted library, by the text in them and their names. Two rules of the sort are left out:
/// measured on a real library, "shaped like a phone screen" and "no EXIF and low resolution" marked family photos almost only.
/// Reading a big library takes hours the first time, so what was read is kept in <see cref="CacheFileName"/>, saved every few
/// minutes, and a search that is cancelled returns what it found. Files in reviewed day folders are not looked at.
/// </summary>
internal static class ContentSearch
{
    public const string CacheFileName = "_content-cache.tsv";

    /// <summary>First line of the cache; one made by another way of reading is ignored and rebuilt.</summary>
    internal const string CacheHeader = "#mediadirectory-content v1";

    /// <summary>How often what was read is saved while searching.</summary>
    internal static TimeSpan SaveEvery { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>What a file is, by its name and what was read in it (null when it was not); null for one to leave alone.</summary>
    internal static (FindKind Kind, string Reason)? Judge(string fileName, FileContent? content)
    {
        bool isVideo = MediaOrganizer.IsVideo(fileName);
        VideoContent? video = isVideo && content is not null ? new(content.Width, content.Height, content.TextCharacters) : null;
        if (VideoClassifier.PromotionReason(fileName, video) is { } promotion)
        {
            return (FindKind.Memes, promotion);
        }

        if (isVideo)
        {
            if (VideoClassifier.ReviewReason(fileName, video) is { } text)
            {
                return (FindKind.Doubtful, text);
            }
        }
        else if (content is { Camera: false })
        {
            var seen = new ClassifierResult(content.Faces, content.TextCharacters);
            if (seen.IsFlyerOrMeme)
            {
                return (FindKind.Memes, seen.ToString());
            }

            if (seen.IsInTextGreyZone)
            {
                return (FindKind.Doubtful, $"some text and no faces ({seen.TextCharacters} characters)");
            }
        }

        // Screenshots and stickers, by name. The weak signals (no EXIF, low resolution) need the metadata, not given here.
        List<SuspicionReason> reasons = SuspicionRules.GetReasons(fileName, isVideo, MediaMetadata.Empty);
        return reasons.Count > 0 ? (FindKind.Doubtful, string.Join(", ", reasons.Select(r => r.Text))) : null;
    }

    /// <summary>Whether the name is not enough to tell and the file can be read.</summary>
    internal static bool NeedsReading(string fileName) => MediaOrganizer.IsVideo(fileName)
        ? VideoClassifier.NeedsReading(fileName)
        : MediaOrganizer.IsClassifiable(fileName) && VideoClassifier.PromotionReason(fileName, null) is null;

    public static async Task<ContentResult> RunAsync(string root, NearDuplicateMedia media, IProgress<ScanProgress>? progress,
        CancellationToken token = default, Func<Task<IContentReader?>>? createReader = null)
    {
        root = Path.GetFullPath(root);
        createReader ??= async () => await ContentClassifier.TryCreateAsync().ConfigureAwait(false);
        progress?.Report(new ScanProgress(ScanStage.ReadingContent, 0, 0));
        List<FileInfo> files = [.. LibrarySearch.Files(root, media).Where(f => !SimilarityRules.IsInReviewedFolder(f.FullName))];
        string cachePath = Path.Combine(root, CacheFileName);
        Dictionary<string, Remembered> old = LoadCache(cachePath);
        var fresh = new ConcurrentDictionary<string, Remembered>(StringComparer.OrdinalIgnoreCase);
        var found = new ConcurrentBag<FoundFile>();

        IContentReader? first = await createReader().ConfigureAwait(false);
        var readers = new ConcurrentBag<IContentReader>();
        if (first is not null)
        {
            readers.Add(first);
        }

        bool videosNotChecked = files.Any(f => MediaOrganizer.IsVideo(f.Name) && VideoClassifier.NeedsReading(f.Name) && !Known(old, f)) &&
            !NearDuplicateSearch.VideoToolAvailable();

        void Take(FileInfo file, FileContent? content)
        {
            if (Judge(file.Name, content) is { } verdict)
            {
                found.Add(new FoundFile(verdict.Kind, file.FullName, file.Length, file.LastWriteTimeUtc.Ticks, verdict.Reason));
            }
        }

        // What needs no reading comes first, at once: a search that is stopped shows it all.
        List<FileInfo> toRead = [];
        foreach (FileInfo file in files)
        {
            if (old.TryGetValue(file.FullName, out Remembered? known) && known.Matches(file))
            {
                fresh[file.FullName] = known;
                Take(file, known.Content);
            }
            else if (NeedsReading(file.Name) && first is not null && !(videosNotChecked && MediaOrganizer.IsVideo(file.Name)))
            {
                toRead.Add(file);
            }
            else
            {
                Take(file, null);
            }
        }

        // WhatsApp's first: that is where nearly all of it is.
        toRead = [.. toRead.OrderBy(f => VideoClassifier.IsFromWhatsApp(f.Name) ? 0 : 1)];
        int remembered = files.Count - toRead.Count;
        int done = remembered;
        int unreadable = 0;
        progress?.Report(new ScanProgress(ScanStage.ReadingContent, done, files.Count, remembered));
        var saving = new Lock();
        var sinceSaved = Stopwatch.StartNew();
        bool stopped = false;
        try
        {
            var parallel = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 2) };
            await Parallel.ForEachAsync(toRead, parallel, async (file, ct) =>
            {
                IContentReader? reader = readers.TryTake(out IContentReader? free) ? free : await createReader().ConfigureAwait(false);
                FileContent? content = null;
                try
                {
                    content = reader is null ? null : await ReadAsync(file, reader, ct).ConfigureAwait(false);
                }
                finally
                {
                    if (reader is not null)
                    {
                        readers.Add(reader);
                    }
                }

                if (content is not null)
                {
                    fresh[file.FullName] = new Remembered(file.FullName, file.Length, file.LastWriteTimeUtc.Ticks, content);
                }
                else if (File.Exists(file.FullName)) // one moved meanwhile is not a damaged file
                {
                    Interlocked.Increment(ref unreadable);
                }

                Take(file, content);
                int n = Interlocked.Increment(ref done);
                if (n % 5 == 0 || n == files.Count)
                {
                    progress?.Report(new ScanProgress(ScanStage.ReadingContent, n, files.Count, remembered));
                }

                if (saving.TryEnter())
                {
                    try
                    {
                        if (sinceSaved.Elapsed >= SaveEvery)
                        {
                            SaveCache(cachePath, old, fresh);
                            sinceSaved.Restart();
                        }
                    }
                    finally
                    {
                        saving.Exit();
                    }
                }
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            stopped = true; // hours of reading are not thrown away: what was found is shown
        }
        finally
        {
            SaveCache(cachePath, old, fresh);
        }

        return new ContentResult([.. found.Where(f => File.Exists(f.Path)).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)], done, unreadable)
        {
            Stopped = stopped,
            ClassifierUnavailable = first is null,
            VideosNotChecked = videosNotChecked,
        };
    }

    private static async Task<FileContent?> ReadAsync(FileInfo file, IContentReader reader, CancellationToken token)
    {
        if (MediaOrganizer.IsVideo(file.Name))
        {
            return await VideoClassifier.ReadAsync(file.FullName, reader.CountTextAsync, token).ConfigureAwait(false) is { } video
                ? new FileContent(false, 0, video.TextCharacters, video.Width, video.Height)
                : null;
        }

        MediaMetadata metadata = MediaMetadata.Read(file.FullName);
        if (metadata.HasCameraInfo)
        {
            // Signs and posters in a camera photo fool the OCR: never judged by its text, so it is not read (far faster).
            return new FileContent(true, 0, 0, metadata.Width, metadata.Height);
        }

        return await reader.AnalyzeAsync(file.FullName).ConfigureAwait(false) is { } seen
            ? new FileContent(false, seen.FaceCount, seen.TextCharacters, metadata.Width, metadata.Height)
            : null;
    }

    private static bool Known(Dictionary<string, Remembered> old, FileInfo file) =>
        old.TryGetValue(file.FullName, out Remembered? known) && known.Matches(file);

    private sealed record Remembered(string Path, long Size, long Ticks, FileContent Content)
    {
        public bool Matches(FileInfo file) => Size == file.Length && Ticks == file.LastWriteTimeUtc.Ticks;
    }

    private static Dictionary<string, Remembered> LoadCache(string path)
    {
        var result = new Dictionary<string, Remembered>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(path))
            {
                return result;
            }

            using IEnumerator<string> lines = File.ReadLines(path).GetEnumerator();
            if (!lines.MoveNext() || lines.Current != CacheHeader)
            {
                return result;
            }

            while (lines.MoveNext())
            {
                string[] p = lines.Current.Split('\t');
                if (p.Length == 8 && long.TryParse(p[1], CultureInfo.InvariantCulture, out long size) &&
                    long.TryParse(p[2], CultureInfo.InvariantCulture, out long ticks) && p[3] is "0" or "1" &&
                    int.TryParse(p[4], CultureInfo.InvariantCulture, out int faces) && int.TryParse(p[5], CultureInfo.InvariantCulture, out int text) &&
                    int.TryParse(p[6], CultureInfo.InvariantCulture, out int width) && int.TryParse(p[7], CultureInfo.InvariantCulture, out int height))
                {
                    result[p[0]] = new Remembered(p[0], size, ticks, new FileContent(p[3] == "1", faces, text, width, height));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A cache that cannot be read is just rebuilt.
        }

        return result;
    }

    private static void SaveCache(string path, Dictionary<string, Remembered> old, IReadOnlyDictionary<string, Remembered> fresh)
    {
        string temporary = path + ".tmp"; // swapped in whole: a stop halfway leaves the list as it was
        try
        {
            File.WriteAllLines(temporary, SimilarFinder.MergeCache(old, fresh).Values.Select(r => string.Join('\t', r.Path,
                r.Size.ToString(CultureInfo.InvariantCulture), r.Ticks.ToString(CultureInfo.InvariantCulture), r.Content.Camera ? "1" : "0",
                r.Content.Faces.ToString(CultureInfo.InvariantCulture), r.Content.TextCharacters.ToString(CultureInfo.InvariantCulture),
                r.Content.Width.ToString(CultureInfo.InvariantCulture), r.Content.Height.ToString(CultureInfo.InvariantCulture))).Prepend(CacheHeader));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The cache is only a speed-up; the next save writes over what is left.
        }
    }
}
