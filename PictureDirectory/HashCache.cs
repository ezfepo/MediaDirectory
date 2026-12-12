using System.Security.Cryptography;

namespace PictureDirectory;

/// <summary>
/// Persistent SHA-256 cache for library files, keyed by path + size + last-write time, so
/// re-scanning a large library (e.g. D:\Pictures) only hashes files that are new or changed.
/// Stored inside the library itself, as <c>&lt;library&gt;\_hash-cache.tsv</c>. Without a library
/// the cache lives only in memory.
/// </summary>
internal sealed class HashCache
{
    public const string FileName = "_hash-cache.tsv";

    private readonly string? _cachePath;

    private readonly Dictionary<string, (long Size, long Ticks, string Hash)> _entries =
        new(StringComparer.OrdinalIgnoreCase);

    private bool _dirty;

    private HashCache(string? cachePath) => _cachePath = cachePath;

    public static HashCache Load(string? libraryRoot)
    {
        string? cachePath = !string.IsNullOrWhiteSpace(libraryRoot) && System.IO.Directory.Exists(libraryRoot)
            ? Path.Combine(libraryRoot, FileName)
            : null;

        var cache = new HashCache(cachePath);
        if (cachePath is not null)
        {
            ReadInto(cachePath, cache._entries);
        }

        return cache;
    }

    public string GetHash(string path)
    {
        var info = new FileInfo(path);
        long ticks = info.LastWriteTimeUtc.Ticks;

        if (_entries.TryGetValue(path, out var entry) && entry.Size == info.Length && entry.Ticks == ticks)
        {
            return entry.Hash;
        }

        string hash = ComputeHash(path);
        _entries[path] = (info.Length, ticks, hash);
        _dirty = true;
        return hash;
    }

    /// <summary>
    /// Writes the cache back to the library. The file on disk is re-read first and merged, so entries
    /// saved meanwhile by another running instance are kept (this instance's entries win on conflict).
    /// </summary>
    public void Save()
    {
        if (!_dirty || _cachePath is null)
        {
            return;
        }

        Dictionary<string, (long Size, long Ticks, string Hash)> merged = new(StringComparer.OrdinalIgnoreCase);
        ReadInto(_cachePath, merged);
        foreach (var (key, value) in _entries)
        {
            merged[key] = value;
        }

        string tempPath = _cachePath + ".tmp";
        File.WriteAllLines(tempPath, merged.Select(e => $"{e.Key}\t{e.Value.Size}\t{e.Value.Ticks}\t{e.Value.Hash}"));
        File.Move(tempPath, _cachePath, overwrite: true);
        _dirty = false;
    }

    public static string ComputeHash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 1 << 20, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void ReadInto(string cachePath, Dictionary<string, (long Size, long Ticks, string Hash)> entries)
    {
        try
        {
            if (!File.Exists(cachePath))
            {
                return;
            }

            foreach (string line in File.ReadLines(cachePath))
            {
                string[] parts = line.Split('\t');
                if (parts.Length == 4 && long.TryParse(parts[1], out long size) && long.TryParse(parts[2], out long ticks))
                {
                    entries[parts[0]] = (size, ticks, parts[3]);
                }
            }
        }
        catch (IOException)
        {
            // A broken or locked cache only costs re-hashing.
        }
    }
}
