namespace MediaDirectory.Tests;

public class DuplicateFinderTests
{
    private static DuplicateFinder Create(TempFolder dir, string? library, params string[] batch) =>
        DuplicateFinder.Create(library, batch, HashCache.Load(library));

    [Fact]
    public void Finds_an_identical_file_in_the_library_even_in_a_subfolder()
    {
        using var dir = new TempFolder();
        string original = dir.Write("lib/2020/a.jpg", "same bytes");
        string incoming = dir.Write("lib/new.jpg", "same bytes");
        dir.Write("lib/2020/other.jpg", "different!!");

        DuplicateFinder finder = Create(dir, dir.Combine("lib"), incoming);

        Assert.Equal(1 + 1, finder.LibraryFileCount);
        Assert.Equal(original, finder.FindDuplicate(incoming));
    }

    [Fact]
    public void The_compressors_temporary_output_is_not_a_library_file()
    {
        using var dir = new TempFolder();
        dir.Write("lib/2020/clip.compressing.mp4", "same bytes");
        string incoming = dir.Write("lib/new.mp4", "same bytes");

        DuplicateFinder finder = Create(dir, dir.Combine("lib"), incoming);

        Assert.Equal(0, finder.LibraryFileCount); // the incoming file is not counted, and the temporary one is skipped
        Assert.Null(finder.FindDuplicate(incoming));
    }

    [Fact]
    public void A_file_is_never_a_duplicate_of_the_compression_record_of_its_own_path()
    {
        using var dir = new TempFolder();
        string video = dir.Write("lib/inbox/clip.mov", "the only copy");
        string copy = dir.Write("lib/inbox/clip copy.mov", "the only copy");
        // Left behind by a compression that failed after recording the original.
        dir.Write("lib/" + VideoCompressor.CompressedListFileName, $"13\t{HashCache.ComputeHash(video)}\t{video}\r\n");

        DuplicateFinder finder = Create(dir, dir.Combine("lib"), video, copy);

        Assert.Null(finder.FindDuplicate(video));
        Assert.NotNull(finder.FindDuplicate(copy)); // a real copy is still caught
    }

    [Theory]
    [InlineData("clip.mp4", true)]
    [InlineData("clip.compressing.mp4", false)]
    [InlineData(@"C:\x\CLIP.Compressing.MOV", false)]
    [InlineData("compressing.mp4", true)]
    [InlineData("notes.txt", false)]
    public void IsSupported_leaves_out_the_compressors_temporary_files(string name, bool expected) =>
        Assert.Equal(expected, MediaOrganizer.IsSupported(name));

    [Fact]
    public void Same_size_but_different_content_is_not_a_duplicate()
    {
        using var dir = new TempFolder();
        dir.Write("lib/a.jpg", "aaaa");
        string incoming = dir.Write("lib/b.jpg", "bbbb");

        Assert.Null(Create(dir, dir.Combine("lib"), incoming).FindDuplicate(incoming));
    }

    [Fact]
    public void Catches_copies_inside_the_batch_and_follows_a_relocated_file()
    {
        using var dir = new TempFolder();
        string first = dir.Write("lib/one.jpg", "twin");
        string second = dir.Write("lib/two.jpg", "twin");
        DuplicateFinder finder = Create(dir, dir.Combine("lib"), first, second);

        Assert.Null(finder.FindDuplicate(first));

        string moved = dir.Combine("lib", "2024-01-01", "one.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        File.Move(first, moved);
        finder.Relocate(first, moved);

        Assert.Equal(moved, finder.FindDuplicate(second));
    }

    [Fact]
    public void Ignores_unsupported_files_the_duplicates_folder_and_the_batch_itself()
    {
        using var dir = new TempFolder();
        string incoming = dir.Write("lib/new.jpg", "payload");
        dir.Write("lib/notes.txt", "payload");
        dir.Write($"lib/{MediaOrganizer.DuplicatesFolder}/old.jpg", "payload");

        DuplicateFinder finder = Create(dir, dir.Combine("lib"), incoming);

        Assert.Equal(0, finder.LibraryFileCount);
        Assert.Null(finder.FindDuplicate(incoming));
    }

    [Fact]
    public void Without_a_library_only_the_batch_is_compared()
    {
        using var dir = new TempFolder();
        string a = dir.Write("a.jpg", "twin");
        string b = dir.Write("b.jpg", "twin");

        foreach (string? library in new string?[] { null, "", "  ", dir.Combine("missing") })
        {
            DuplicateFinder finder = DuplicateFinder.Create(library, [a, b], HashCache.Load(null));
            Assert.Equal(0, finder.LibraryFileCount);
            Assert.Null(finder.FindDuplicate(a));
            Assert.Equal(a, finder.FindDuplicate(b));
        }
    }

    [Fact]
    public void Compressed_originals_still_count_as_part_of_the_library()
    {
        using var dir = new TempFolder();
        string incoming = dir.Write("lib/clip.mp4", "video-bytes");
        string hash = HashCache.ComputeHash(incoming);
        long size = new FileInfo(incoming).Length;
        dir.Write($"lib/{VideoCompressor.CompressedListFileName}",
            $"\uFEFF{size}\t{hash}\tD:\\old\\clip.mov\nnot a valid line\n1\tonlytwo\n");

        string? found = Create(dir, dir.Combine("lib"), incoming).FindDuplicate(incoming);

        Assert.Equal("D:\\old\\clip.mov (compressed)", found);
    }

    [Fact]
    public void A_candidate_that_cannot_be_read_is_skipped_not_reported_as_a_duplicate()
    {
        using var dir = new TempFolder();
        string locked = dir.Write("lib/locked.jpg", "same bytes");
        string incoming = dir.Write("lib/new.jpg", "same bytes");
        DuplicateFinder finder = Create(dir, dir.Combine("lib"), incoming);

        using var hold = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.Null(finder.FindDuplicate(incoming));
    }
}
