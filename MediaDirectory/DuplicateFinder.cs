namespace MediaDirectory;

/// <summary>
/// Detects exact (byte-for-byte) duplicates of incoming files, both against an existing library
/// folder and against files earlier in the same batch. Files are grouped by size first, so only
/// files whose size matches a candidate ever get hashed.
/// </summary>
internal sealed class DuplicateFinder
{
    internal const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;

    private sealed class Entry(string path, bool fromLibrary)
    {
        public string Path { get; set; } = path;
        public bool FromLibrary { get; } = fromLibrary;
        public string? Hash { get; set; }

        /// <summary>For a compressed original: the path the original had when it was compressed.</summary>
        public string? RecordedPath { get; init; }
    }

    private readonly Dictionary<long, List<Entry>> _bySize = [];
    private readonly Dictionary<string, Entry> _batchByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashCache _cache;

    private DuplicateFinder(HashCache cache) => _cache = cache;

    public int LibraryFileCount { get; private set; }

    public static DuplicateFinder Create(string? libraryRoot, IEnumerable<string> batchFiles, HashCache cache,
        CancellationToken token = default)
    {
        var finder = new DuplicateFinder(cache);

        if (string.IsNullOrWhiteSpace(libraryRoot) || !System.IO.Directory.Exists(libraryRoot))
        {
            return finder;
        }

        var excluded = new HashSet<string>(batchFiles.Select(System.IO.Path.GetFullPath), StringComparer.OrdinalIgnoreCase);
        string duplicatesSegment = $"{System.IO.Path.DirectorySeparatorChar}{MediaOrganizer.DuplicatesFolder}{System.IO.Path.DirectorySeparatorChar}";

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.Offline,
        };

        foreach (FileInfo file in new DirectoryInfo(libraryRoot).EnumerateFiles("*", options))
        {
            token.ThrowIfCancellationRequested();
            if (!MediaOrganizer.IsSupported(file.Name) ||
                (file.Attributes & RecallOnDataAccess) != 0 || // cloud-only placeholder: hashing would download it
                file.FullName.Contains(duplicatesSegment, StringComparison.OrdinalIgnoreCase) ||
                excluded.Contains(file.FullName))
            {
                continue;
            }

            finder.Add(file.Length, new Entry(file.FullName, fromLibrary: true));
            finder.LibraryFileCount++;
        }

        finder.AddCompressedOriginals(libraryRoot);
        return finder;
    }

    /// <summary>Originals replaced by <see cref="VideoCompressor"/> still count as part of the library.</summary>
    private void AddCompressedOriginals(string libraryRoot)
    {
        string list = System.IO.Path.Combine(libraryRoot, VideoCompressor.CompressedListFileName);
        if (!File.Exists(list))
        {
            return;
        }

        foreach (string line in File.ReadLines(list))
        {
            string[] parts = line.Split('\t');
            if (parts.Length == 3 && long.TryParse(parts[0].TrimStart('\uFEFF'), out long size))
            {
                Add(size, new Entry($"{parts[2]} (compressed)", fromLibrary: true) { Hash = parts[1], RecordedPath = parts[2] });
            }
        }
    }

    /// <summary>
    /// Returns the path of an existing identical file, or null if <paramref name="filePath"/> is new
    /// (in which case it is remembered so later copies in the batch are caught).
    /// </summary>
    public string? FindDuplicate(string filePath)
    {
        long size = new FileInfo(filePath).Length;
        string? hash = null;

        if (_bySize.TryGetValue(size, out List<Entry>? candidates))
        {
            hash = HashCache.ComputeHash(filePath);
            foreach (Entry candidate in candidates)
            {
                // A compression that failed may have left its record behind while the original stayed where it was:
                // that file is not a copy of itself.
                if (candidate.RecordedPath is { } recorded &&
                    string.Equals(System.IO.Path.GetFullPath(recorded), System.IO.Path.GetFullPath(filePath), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    candidate.Hash ??= candidate.FromLibrary
                        ? _cache.GetHash(candidate.Path)
                        : HashCache.ComputeHash(candidate.Path);
                }
                catch (IOException)
                {
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                if (string.Equals(candidate.Hash, hash, StringComparison.Ordinal))
                {
                    return candidate.Path;
                }
            }
        }

        var entry = new Entry(filePath, fromLibrary: false) { Hash = hash };
        Add(size, entry);
        _batchByPath[filePath] = entry;
        return null;
    }

    /// <summary>Keeps track of a batch file after it has been moved.</summary>
    public void Relocate(string oldPath, string newPath)
    {
        if (_batchByPath.Remove(oldPath, out Entry? entry))
        {
            entry.Path = newPath;
            _batchByPath[newPath] = entry;
        }
    }

    private void Add(long size, Entry entry)
    {
        if (!_bySize.TryGetValue(size, out List<Entry>? list))
        {
            list = [];
            _bySize[size] = list;
        }

        list.Add(entry);
    }
}
