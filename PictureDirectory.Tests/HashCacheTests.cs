namespace PictureDirectory.Tests;

public class HashCacheTests
{
    // SHA-256 of "abc".
    private const string AbcHash = "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";

    [Fact]
    public void ComputeHash_is_the_sha256_in_upper_hex()
    {
        using var dir = new TempFolder();

        Assert.Equal(AbcHash, HashCache.ComputeHash(dir.Write("a.bin", "abc")));
    }

    [Fact]
    public void Without_a_library_the_cache_lives_in_memory_only()
    {
        using var dir = new TempFolder();
        string file = dir.Write("a.bin", "abc");
        HashCache cache = HashCache.Load(null);

        Assert.Equal(AbcHash, cache.GetHash(file));
        cache.Save();

        Assert.Empty(Directory.GetFiles(dir.Path, HashCache.FileName));
        Assert.NotNull(HashCache.Load(Path.Combine(dir.Path, "does-not-exist")));
    }

    [Fact]
    public void Save_writes_the_file_and_a_new_instance_reuses_it_without_rehashing()
    {
        using var dir = new TempFolder();
        string file = dir.Write("lib/a.bin", "abc");
        HashCache first = HashCache.Load(dir.Path);
        first.GetHash(file);
        first.Save();

        string cacheFile = dir.Combine(HashCache.FileName);
        Assert.True(File.Exists(cacheFile));
        Assert.False(File.Exists(cacheFile + ".tmp"));

        // Tamper with the stored hash: a reused entry proves the file was not hashed again.
        File.WriteAllText(cacheFile, File.ReadAllText(cacheFile).Replace(AbcHash, "CACHED"));
        Assert.Equal("CACHED", HashCache.Load(dir.Path).GetHash(file));
    }

    [Fact]
    public void A_changed_size_or_timestamp_invalidates_the_entry()
    {
        using var dir = new TempFolder();
        string file = dir.Write("lib/a.bin", "abc");
        HashCache cache = HashCache.Load(dir.Path);
        cache.GetHash(file);
        cache.Save();
        string cacheFile = dir.Combine(HashCache.FileName);
        File.WriteAllText(cacheFile, File.ReadAllText(cacheFile).Replace(AbcHash, "STALE"));

        File.SetLastWriteTimeUtc(file, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal(AbcHash, HashCache.Load(dir.Path).GetHash(file));

        File.WriteAllText(cacheFile, File.ReadAllText(cacheFile).Replace(AbcHash, "STALE"));
        File.WriteAllText(file, "abcd");
        Assert.NotEqual("STALE", HashCache.Load(dir.Path).GetHash(file));
    }

    [Fact]
    public void Save_merges_entries_written_meanwhile_by_another_instance()
    {
        using var dir = new TempFolder();
        string a = dir.Write("lib/a.bin", "abc");
        string b = dir.Write("lib/b.bin", "other");
        HashCache first = HashCache.Load(dir.Path);
        HashCache second = HashCache.Load(dir.Path);

        first.GetHash(a);
        second.GetHash(b);
        first.Save();
        second.Save();

        string[] lines = File.ReadAllLines(dir.Combine(HashCache.FileName));
        Assert.Equal(2, lines.Length);
        Assert.Contains(lines, l => l.StartsWith(a + "\t", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith(b + "\t", StringComparison.Ordinal));
    }

    [Fact]
    public void Save_does_nothing_when_nothing_changed()
    {
        using var dir = new TempFolder();
        HashCache.Load(dir.Path).Save();

        Assert.False(File.Exists(dir.Combine(HashCache.FileName)));
    }

    [Fact]
    public void Malformed_cache_lines_are_skipped()
    {
        using var dir = new TempFolder();
        string file = dir.Write("lib/a.bin", "abc");
        dir.Write(HashCache.FileName, "garbage\nonly\ttwo\nx\tnotanumber\t1\thash\n");

        Assert.Equal(AbcHash, HashCache.Load(dir.Path).GetHash(file));
    }

    [Fact]
    public void A_locked_cache_file_only_costs_re_hashing()
    {
        using var dir = new TempFolder();
        string cacheFile = dir.Write(HashCache.FileName, "x\t1\t2\thash");
        string file = dir.Write("a.bin", "abc");

        using var hold = new FileStream(cacheFile, FileMode.Open, FileAccess.Read, FileShare.None);
        HashCache cache = HashCache.Load(dir.Path);

        Assert.Equal(AbcHash, cache.GetHash(file));
    }

    [Fact]
    public void Malformed_cache_lines_are_ignored()
    {
        using var dir = new TempFolder();
        dir.Write(HashCache.FileName, "only\ttwo\nbad\tx\ty\thash\n");
        string file = dir.Write("a.bin", "abc");

        Assert.Equal(AbcHash, HashCache.Load(dir.Path).GetHash(file));
    }
}
