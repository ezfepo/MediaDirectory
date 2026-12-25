namespace MediaDirectory.Tests;

/// <summary>Exact copies, memes and doubtful files on the Near duplicates page, and what Review folders and Activity log make of them.</summary>
[Collection(FfmpegSeamCollection.Name)]
public sealed class LibrarySearchTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly Func<bool> _tool = NearDuplicateSearch.VideoToolAvailable;
    private readonly Func<string, bool> _bin = ReviewFolders.RecycleBinAvailable;

    public LibrarySearchTests()
    {
        NearDuplicateSearch.VideoToolAvailable = () => false;
        ReviewFolders.RecycleBinAvailable = _ => true;
    }

    public void Dispose()
    {
        NearDuplicateSearch.VideoToolAvailable = _tool;
        ReviewFolders.RecycleBinAvailable = _bin;
        _folder.Dispose();
    }

    [Theory]
    [InlineData("IMG-20240101-WA0001.jpg", false, 0, 60, FindKind.Memes)]
    [InlineData("IMG-20240101-WA0001.jpg", false, 0, 20, FindKind.Doubtful)]
    [InlineData("IMG-20240101-WA0001.jpg", false, 0, 19, null)]
    [InlineData("IMG-20240101-WA0001.jpg", false, 2, 100, null)] // people, and not that much text
    [InlineData("IMG_20240101_103559.jpg", true, 0, 500, null)] // a sign in a camera photo
    [InlineData("null-20240101-WA0001.jpg", false, 3, 0, FindKind.Memes)]
    [InlineData("null-20240101-WA0001.mp4", false, 0, 0, FindKind.Memes)]
    [InlineData("VID-20240101-WA0001.mp4", false, 0, 25, FindKind.Doubtful)]
    [InlineData("VID_20240101_103559.mp4", false, 0, 300, null)]
    [InlineData("Screenshot_1.png", false, 1, 0, FindKind.Doubtful)]
    [InlineData("old.jpg", false, 0, 0, null)] // small, without EXIF: old family photos are like that
    public void The_name_and_the_text_decide(string name, bool camera, int faces, int text, object? kind) =>
        Assert.Equal((FindKind?)kind, ContentSearch.Judge(name, new FileContent(camera, faces, text, 480, 1000))?.Kind);

    [Fact]
    public void One_of_each_group_of_exact_copies_is_kept()
    {
        _folder.Write("2024-01-02/a.jpg", "same");
        _folder.Write("2024-01-01/a (2).jpg", "same");
        _folder.Write("2024-01-03/b.jpg", "same");
        _folder.Write("2024-01-03/c.jpg", "diff"); // as long as the others
        _folder.Write("_review/a.jpg", "same");
        _folder.Write("2024-01-01/empty1.jpg", "");
        _folder.Write("2024-01-01/empty2.jpg", "");

        List<FoundFile> found = Exact();

        Assert.Equal([_folder.Combine("2024-01-01/a (2).jpg"), _folder.Combine("2024-01-03/b.jpg")], found.Select(f => f.Path));
        Assert.All(found, f => Assert.Equal(_folder.Combine("2024-01-02/a.jpg"), f.Kept!.Path));
    }

    [Fact]
    public void A_file_in_a_reviewed_day_folder_is_the_one_kept_and_never_moves()
    {
        _folder.Write("2024-01-01/a.jpg", "same");
        _folder.Write("2024-01-05 Birthday/a.jpg", "same");
        _folder.Write("2024-01-06 Party/a.jpg", "same");

        FoundFile copy = Assert.Single(Exact());

        Assert.Equal(_folder.Combine("2024-01-01/a.jpg"), copy.Path);
        Assert.Equal(_folder.Combine("2024-01-05 Birthday/a.jpg"), copy.Kept!.Path);
    }

    [Fact]
    public void A_junction_does_not_make_a_file_a_copy_of_itself()
    {
        _folder.Write("2024-01-01/a.jpg", "same");
        string link = _folder.Combine("link");
        using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
            $"/c mklink /J \"{link}\" \"{_folder.Combine("2024-01-01")}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!)
        {
            mklink.WaitForExit();
        }

        try
        {
            Assert.True(File.Exists(Path.Combine(link, "a.jpg")));
            Assert.Empty(Exact());
        }
        finally
        {
            Directory.Delete(link); // the link only
        }
    }

    [Fact]
    public void Moved_files_go_back_exactly_where_they_were()
    {
        string copy = _folder.Write("2024/2024-01/2024-01-03/b.jpg", "same");
        string kept = _folder.Write("2024/2024-01/2024-01-01/a.jpg", "same");

        Assert.Equal((1, 0), SetAside.Move(_folder.Path, Exact(), null));
        Assert.False(File.Exists(copy));

        ReviewItem item = Assert.Single(ReviewFolders.Find(_folder.Path));
        Assert.Equal("_duplicates", item.Folder);
        Assert.Equal(kept, item.Kept);
        Assert.Null(item.RecycleProblem);
        Assert.Equal(copy, ReviewFolders.BackTarget(item, groupByMonth: false));
        Assert.Equal(1, ReviewFolders.MoveBack(_folder.Path, [item], groupByMonth: false).Done);
        Assert.True(File.Exists(copy));
    }

    [Fact]
    public void A_copy_whose_kept_file_is_gone_does_not_go_to_the_bin()
    {
        _folder.Write("2024-01-03/b.jpg", "same");
        string kept = _folder.Write("2024-01-01/a.jpg", "same");
        SetAside.Move(_folder.Path, Exact(), null);
        File.Delete(kept);

        Assert.NotNull(Assert.Single(ReviewFolders.Find(_folder.Path)).RecycleProblem);
    }

    [Fact]
    public void Nothing_that_changed_since_the_search_moves()
    {
        string changedCopy = _folder.Write("2024-01-03/b.jpg", "same");
        _folder.Write("2024-01-01/a.jpg", "same");
        string otherCopy = _folder.Write("2024-01-04/d.jpg", "other");
        string changedKept = _folder.Write("2024-01-02/c.jpg", "other");
        List<FoundFile> found = Exact();
        File.WriteAllText(changedCopy, "edit");
        File.SetLastWriteTimeUtc(changedCopy, DateTime.UtcNow.AddMinutes(1));
        File.WriteAllText(changedKept, "edited");

        Assert.Equal((0, 2), SetAside.Move(_folder.Path, found, null));

        Assert.True(File.Exists(changedCopy));
        Assert.True(File.Exists(otherCopy));
        Assert.False(File.Exists(_folder.Combine(SetAside.LogFileName)));
    }

    [Fact]
    public void Nothing_moves_when_the_log_cannot_be_written()
    {
        string copy = _folder.Write("2024-01-03/b.jpg", "same");
        _folder.Write("2024-01-01/a.jpg", "same");
        using FileStream busy = File.Open(_folder.Combine(SetAside.LogFileName), FileMode.Create, FileAccess.Write, FileShare.None);

        IOException error = Assert.Throws<IOException>(() => SetAside.Move(_folder.Path, Exact(), null));

        Assert.StartsWith("Nothing was moved", error.Message);
        Assert.True(File.Exists(copy));
    }

    [Fact]
    public void A_row_that_fails_puts_its_file_back()
    {
        string copy = _folder.Write("2024-01-03/b.jpg", "same");
        _folder.Write("2024-01-01/a.jpg", "same");
        List<FoundFile> moved = [];

        Assert.Throws<IOException>(() => SetAside.Move(_folder.Path, Exact(), null, moved, _ => new StreamWriter(new FullDisk())));

        Assert.True(File.Exists(copy));
        Assert.Empty(moved);
    }

    [Fact]
    public async Task What_was_read_is_remembered()
    {
        _folder.Write("2024-01-01/IMG-20240101-WA0001.jpg", "flyer");
        _folder.Write("2024-01-01/IMG-20240101-WA0002.jpg", "photo");
        _folder.Write("2024-01-05 Birthday/IMG-20240105-WA0001.jpg", "flyer");
        var reader = new FakeReader();

        LibrarySearchResult first = await Search(reader, FindKind.Memes);
        LibrarySearchResult second = await Search(reader, FindKind.Memes, FindKind.Doubtful);

        Assert.Equal(_folder.Combine("2024-01-01/IMG-20240101-WA0001.jpg"), Assert.Single(first.Found).Path);
        Assert.Equal(first.Found.Select(f => f.Path), second.Found.Select(f => f.Path));
        Assert.Equal(2, reader.Read.Count); // neither the reviewed folder nor anything twice

        _folder.Write("2024-01-01/IMG-20240101-WA0002.jpg", "now a flyer");
        Assert.Equal(2, (await Search(reader, FindKind.Memes)).Found.Count);
        Assert.Equal(3, reader.Read.Count);
    }

    [Fact]
    public async Task A_search_that_is_stopped_shows_what_it_found_and_goes_on_from_there()
    {
        for (int i = 0; i < 40; i++)
        {
            _folder.Write($"2024-01-01/IMG-20240101-WA{i:0000}.jpg", "flyer " + i);
        }

        using var stop = new CancellationTokenSource();
        var reader = new FakeReader { AfterRead = n => { if (n >= 5) { stop.Cancel(); } } }; // readers in parallel can step over 5
        LibrarySearchResult result = await Search(reader, stop.Token, FindKind.Memes);
        int read = reader.Read.Count;

        Assert.True(result.Stopped);
        Assert.InRange(read, 5, 39);
        Assert.Equal(read, result.Found.Count);
        Assert.Equal(40, (await Search(reader, FindKind.Memes)).Found.Count);
        Assert.Equal(40, reader.Read.Count);
    }

    [Fact]
    public async Task Files_the_person_kept_stop_showing_until_they_change_or_are_shown_again()
    {
        string kept = _folder.Write("2024-01-01/IMG-20240101-WA0001.jpg", "flyer one");
        _folder.Write("2024-01-01/IMG-20240101-WA0002.jpg", "flyer two");
        var reader = new FakeReader();
        LibrarySearchResult first = await Search(reader, FindKind.Memes);

        Assert.True(KeptFiles.Add(_folder.Path, first.Found.Where(f => f.Path == kept)));
        LibrarySearchResult second = await Search(reader, FindKind.Memes);

        Assert.Equal(_folder.Combine("2024-01-01/IMG-20240101-WA0002.jpg"), Assert.Single(second.Found).Path);
        Assert.Equal(1, second.Kept);
        Assert.Contains(LibrarySearch.Notes(second), n => n.Contains("1 file you chose to keep is not shown"));

        _folder.Write("2024-01-01/IMG-20240101-WA0001.jpg", "flyer one, edited"); // another size: looked at again
        Assert.Equal(2, (await Search(reader, FindKind.Memes)).Found.Count);

        _folder.Write("2024-01-01/IMG-20240101-WA0001.jpg", "flyer one");
        File.SetLastWriteTimeUtc(kept, new DateTime(first.Found.First(f => f.Path == kept).Ticks, DateTimeKind.Utc));
        Assert.Single((await Search(reader, FindKind.Memes)).Found);

        Assert.True(KeptFiles.Clear(_folder.Path));
        Assert.Equal(2, (await Search(reader, FindKind.Memes)).Found.Count);
    }

    [Fact]
    public void A_list_of_kept_files_that_is_not_ours_is_never_written_over()
    {
        string path = _folder.Write(KeptFiles.FileName, "somebody else's notes");
        var file = new FoundFile(FindKind.Memes, _folder.Combine("a.jpg"), 1, 1, "");

        Assert.False(KeptFiles.Add(_folder.Path, [file]));
        Assert.False(KeptFiles.Load(_folder.Path).Contains(file));
        Assert.True(KeptFiles.Clear(_folder.Path));
        Assert.Equal("somebody else's notes", File.ReadAllText(path));
    }

    [Fact]
    public async Task Without_ffmpeg_or_the_classifier_the_names_still_count_and_the_notes_say_so()
    {
        _folder.Write("2024-01-01/null-20240101-WA0001.mp4", "promotion");
        _folder.Write("2024-01-01/VID-20240101-WA0002.mp4", "video");

        LibrarySearchResult result = await LibrarySearch.RunAsync(Request(FindKind.Memes), null, default, () => Task.FromResult<IContentReader?>(null));

        Assert.Single(result.Found);
        Assert.Equal(2, LibrarySearch.Notes(result).Count);
    }

    [Fact]
    public async Task Memes_go_back_to_their_folder_and_show_in_the_activity_log()
    {
        string meme = _folder.Write("2024/2024-01/2024-01-09/IMG-20240101-WA0001.jpg", "flyer");
        LibrarySearchResult result = await Search(new FakeReader(), FindKind.Memes);

        SetAside.Move(_folder.Path, result.Found, null);

        ReviewItem item = Assert.Single(ReviewFolders.Find(_folder.Path));
        Assert.Equal(meme, ReviewFolders.BackTarget(item, groupByMonth: true)); // not the day its name says
        Assert.Contains("80 text characters", item.Reason);
        ActivityRun run = Assert.Single(ActivityLog.Find(_folder.Path));
        Assert.Equal("1 file: 1 to _memes_and_flyers", run.Summary);
        Assert.Equal("Near duplicates", run.KindText);
        Assert.True(File.Exists(Assert.Single(run.Entries).Path));
    }

    [Fact]
    public void A_later_sort_of_the_same_name_is_not_taken_for_the_library_file()
    {
        _folder.Write("_review/x.jpg", "sorted here");
        _folder.Write(SetAside.LogFileName, "date;file;moved_to;reason;copy_of\r\n" +
            $"2024-01-01 10:00:00;{_folder.Combine("old/x.jpg")};{_folder.Combine("_review/x.jpg")};text;\r\n");
        _folder.Write(MediaOrganizer.LogFileName, "date;file;destination;reason\r\n2024-02-01 10:00:00;x.jpg;_review;screenshot\r\n");

        ReviewItem item = Assert.Single(ReviewFolders.Find(_folder.Path));

        Assert.Equal("screenshot", item.Reason);
        Assert.False(item.FromLibrary);
    }

    [Fact]
    public void Only_copies_start_ticked() =>
        Assert.Equal([FindKind.LesserCopies, FindKind.ExactCopies], Enum.GetValues<FindKind>().Where(LibrarySearch.StartsTicked));

    [Fact]
    public void The_result_says_how_many_of_each()
    {
        FoundFile meme = new(FindKind.Memes, "a.jpg", 1, 1, "");
        var result = new LibrarySearchResult(new HashSet<FindKind> { FindKind.ExactCopies, FindKind.Memes, FindKind.Doubtful }, new([], 0, 0, 0, false, []), [meme]);

        Assert.Equal("no exact copies, 1 meme or flyer and no doubtful files", LibrarySearch.Describe(result, NearDuplicateMedia.Both));
    }

    private List<FoundFile> Exact() => ExactCopies.Find(_folder.Path, NearDuplicateMedia.Both, null);

    private LibrarySearchRequest Request(params FindKind[] kinds) =>
        new(new NearDuplicateRequest(_folder.Path, NearDuplicateMedia.Both), kinds.ToHashSet());

    private Task<LibrarySearchResult> Search(FakeReader reader, params FindKind[] kinds) => Search(reader, default, kinds);

    private Task<LibrarySearchResult> Search(FakeReader reader, CancellationToken token, params FindKind[] kinds) =>
        LibrarySearch.RunAsync(Request(kinds), null, token, () => Task.FromResult<IContentReader?>(reader));

    /// <summary>A picture whose bytes say "flyer" has a lot of text.</summary>
    private sealed class FakeReader : IContentReader
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Read { get; } = new();

        public Action<int>? AfterRead { get; init; }

        public Task<ClassifierResult?> AnalyzeAsync(string filePath)
        {
            Read.Enqueue(filePath);
            AfterRead?.Invoke(Read.Count);
            return Task.FromResult<ClassifierResult?>(new(0, File.ReadAllText(filePath).Contains("flyer") ? 80 : 0));
        }

        public Task<int?> CountTextAsync(byte[] picture) => Task.FromResult<int?>(0);
    }

    private sealed class FullDisk : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("disk full");
        public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException("disk full");
        public override void Flush() => throw new IOException("disk full");
    }
}
