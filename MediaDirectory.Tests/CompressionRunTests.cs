namespace MediaDirectory.Tests;

[Collection(FfmpegSeamCollection.Name)]
public class CompressionRunTests
{
    private sealed class Recorder : IProgress<CompressProgress>
    {
        public List<CompressProgress> Reports { get; } = [];

        public void Report(CompressProgress value)
        {
            lock (Reports)
            {
                Reports.Add(value);
            }
        }
    }

    private static VideoInfo Info(string path, long size, VideoState state = VideoState.Candidate, double seconds = 10) =>
        new(path, size, 1920, 1080, seconds, 30, 30, "aac", 6000, 1000, state, "h264");

    [Fact]
    public void The_compression_log_has_no_semicolon_inside_a_field()
    {
        using var dir = new TempFolder();
        string log = dir.Combine("log.csv");

        CompressionRun.Log(log, Info(@"D:\v\a.mp4", 1000), "failed", 0, "ffmpeg stopped; disk full");

        string line = File.ReadAllLines(log).Last();
        Assert.Equal(5, line.Count(c => c == ';'));
        Assert.EndsWith(";\"ffmpeg stopped, disk full\"", line);
    }

    [Theory]
    [InlineData("Candidate", true)]
    [InlineData("Convert", true)]
    [InlineData("AlreadySmall", false)]
    [InlineData("Hdr", false)]
    [InlineData("Unreadable", false)]
    public void Only_videos_compress_would_do_something_with_can_be_checked(string state, bool checkable) =>
        Assert.Equal(checkable, Info("a.mp4", 1000, Enum.Parse<VideoState>(state)).CanProcess);

    [Fact]
    public async Task A_video_that_fails_is_left_alone_and_the_run_goes_on()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg { OutputBytes = 700 };
        string big = dir.Write("a/big.mp4", new byte[5000]);
        string tiny = dir.Write("a/tiny.mp4", new byte[500]); // the 700-byte copy is not smaller
        string other = dir.Write("b/other.mp4", new byte[3000]);
        var progress = new Recorder();

        CompressionResult result = await CompressionRun.RunAsync(
            [Info(big, 5000), Info(tiny, 500), Info(other, 3000)], dir.Path, dir.Path, "libx265", fast: true, progress, CancellationToken.None);

        Assert.False(result.Cancelled);
        Assert.Equal([big, other], result.Done.Select(d => d.NewPath));
        Assert.Equal(5000 - 700 + 3000 - 700, result.Saved);
        CompressFailure failure = Assert.Single(result.Failures);
        Assert.Equal(tiny, failure.Video.Path);
        Assert.Equal("Already efficient: the new copy was not smaller", failure.Reason);
        Assert.Equal(0, result.NotTried);
        Assert.Equal(500, new FileInfo(tiny).Length);
        Assert.True(File.Exists(dir.Combine(VideoCompressor.OriginalsFolder, "a", "big.mp4")));

        string[] log = File.ReadAllLines(dir.Combine(CompressionRun.LogFileName));
        Assert.Equal(4, log.Length);
        Assert.Contains("\"compressed\";5000;700", log[1]);
        Assert.Contains("\"Already efficient: the new copy was not smaller\";500;500", log[2]);

        Assert.Equal(new CompressProgress(0, 3, Info(big, 5000), 0), progress.Reports[0]);
        Assert.Equal(2, progress.Reports.Count(p => p.Finished is not null));
        Assert.Equal(tiny, progress.Reports.Single(p => p.Failed is not null).Video.Path);
        Assert.Equal(1.0, progress.Reports.Last(p => p.Finished is not null).Share, 3);
    }

    [Fact]
    public async Task Cancelling_stops_the_run_and_the_rest_are_not_tried()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg();
        string first = dir.Write("first.mp4", new byte[5000]);
        string second = dir.Write("second.mp4", new byte[5000]);
        using var cancellation = new CancellationTokenSource();
        VideoCompressor.EncoderRun = (arguments, _, _, token) =>
        {
            cancellation.Cancel(); // the person presses Cancel while the first video is encoded
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        };

        CompressionResult result = await CompressionRun.RunAsync(
            [Info(first, 5000), Info(second, 5000)], dir.Path, dir.Path, "libx265", fast: false, null, cancellation.Token);

        Assert.True(result.Cancelled);
        Assert.Empty(result.Done);
        Assert.Empty(result.Failures);
        Assert.Equal(2, result.NotTried);
        Assert.Equal(5000, new FileInfo(first).Length);
        Assert.False(Directory.Exists(dir.Combine(VideoCompressor.OriginalsFolder)));
    }

    [Fact]
    public async Task A_conversion_counts_as_converted()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg { OutputBytes = 900 };
        string avi = dir.Write("old.avi", new byte[1000]);

        CompressionResult result = await CompressionRun.RunAsync(
            [Info(avi, 1000, VideoState.Convert)], dir.Path, dir.Path, "libx265", fast: false, null, CancellationToken.None);

        Assert.True(result.AnyConverted);
        Assert.Equal(dir.Combine("old.mp4"), Assert.Single(result.Done).NewPath);
        Assert.Contains("\"converted to mp4\"", File.ReadAllText(dir.Combine(CompressionRun.LogFileName)));
    }

    [Fact]
    public void A_locked_log_sends_the_line_to_a_second_file()
    {
        using var dir = new TempFolder();
        string log = dir.Combine(CompressionRun.LogFileName);
        using (new FileStream(log, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            CompressionRun.Log(log, Info(dir.Combine("x.mp4"), 10), "compressed", 5, "");
        }

        string[] lines = File.ReadAllLines(dir.Combine("_mediadirectory-compression (2).csv"));
        Assert.Equal("date;file;result;bytes before;bytes after;detail", lines[0].TrimStart('\uFEFF'));
        Assert.Contains("\"compressed\";10;5", lines[1]);
    }

    [Theory]
    [InlineData("The new copy is not smaller than the original", "Already efficient: the new copy was not smaller")]
    [InlineData("The new copy does not match the original", "The new copy lost length or sound, so it was discarded")]
    [InlineData("the compressed copy is missing part of the picture", "The new copy lost part of the picture, so it was discarded")]
    [InlineData("Not enough free disk space", "Not enough free disk space")]
    [InlineData("_originals already holds x.mp4", "An original with this name is already in _originals")]
    [InlineData("x.mp4 already exists", "Another file with the new name already exists")]
    [InlineData("ffmpeg failed with code 1", "The encoder failed on this video")]
    [InlineData(@"the original could not be put back and is now at D:\x\_originals\a.mp4", CompressionRun.OriginalMovedReason)]
    [InlineData("something else", "Could not be processed")]
    public void Explain_gives_a_reason_a_person_can_act_on(string message, string expected) =>
        Assert.Equal(expected, CompressionRun.Explain(new InvalidOperationException(message)));

    private static CompressedVideo Done(string name, long before, long after, VideoState state = VideoState.Candidate) =>
        new(Info(name, before, state), name, after);

    private static CompressFailure Failed(string name, string reason = "Not enough free disk space", VideoState state = VideoState.Candidate) =>
        new(Info(name, 100, state), reason, "");

    [Fact]
    public void A_finished_run_says_how_much_deleting_the_originals_frees()
    {
        var result = new CompressionResult(2, [Done("a.mp4", 300_000_000, 100_000_000), Done("b.mp4", 200_000_000, 50_000_000)], [], Cancelled: false);

        Assert.Equal("2 of 2 videos compressed", result.Title);
        Assert.Equal(
            ["The originals are in _originals: deleting it frees about 334 MB from this run. Play a few videos first, that cannot be undone."],
            result.Notes());
        Assert.Empty(result.Retryable);
    }

    [Fact]
    public void A_cancelled_run_with_a_failed_conversion_says_done_and_counts_every_kind()
    {
        var result = new CompressionResult(5,
            [Done("a.avi", 100, 120, VideoState.Convert)],
            [Failed("b.mp4"), Failed("c.mpg", CompressionRun.OriginalMovedReason, VideoState.Convert), Failed("d.mp4", CompressionRun.OriginalMovedReason)],
            Cancelled: true);

        Assert.Equal("Cancelled: 1 of 5 videos done", result.Title);
        Assert.Equal(
        [
            "The originals are in _originals.",
            "Converted videos take about the same space as before; they now play everywhere.",
            "1 video could not be done and stayed as they were; the Status column says why.",
            "2 originals could not be put back and are only in _originals now: move them back by hand.",
            "1 video not tried.",
        ], result.Notes());
        Assert.Equal(["b.mp4"], result.Retryable.Select(f => f.Video.Path));
    }

    [Fact]
    public void A_record_left_in_the_list_is_named_in_the_result()
    {
        var result = new CompressionResult(1, [], [Failed("a.avi", CompressionRun.RecordLeftReason)], Cancelled: false)
        {
            RecordList = @"D:\Videos\_compressed-originals.tsv", // no library: the list is in the compressed folder
        };

        Assert.Equal(
        [
            "1 video could not be done and stayed as they were; the Status column says why.",
            @"1 line of D:\Videos\_compressed-originals.tsv could not be deleted: open that file and delete the line ending in a.avi, or a later sort may take a copy of that video for a duplicate.",
        ], result.Notes());
        Assert.Single(result.Retryable);
    }

    [Fact]
    public void One_original_that_could_not_be_put_back_is_named_in_the_singular()
    {
        var result = new CompressionResult(1, [], [Failed("a.mp4", CompressionRun.OriginalMovedReason)], Cancelled: false);

        Assert.True(result.AnyConverted is false);
        Assert.Equal("0 of 1 video compressed", result.Title);
        Assert.Equal(["1 original could not be put back and is only in _originals now: move it back by hand."], result.Notes());
    }

    [Fact]
    public void Only_a_failure_whose_original_could_not_be_put_back_says_the_original_moved()
    {
        Assert.True(new CompressFailure(Info("a.mp4", 10), CompressionRun.OriginalMovedReason, "").OriginalMoved);
        Assert.False(new CompressFailure(Info("a.mp4", 10), "Not enough free disk space", "").OriginalMoved);
    }

    [Fact]
    public void ScanSummary_groups_the_videos_by_what_can_be_done()
    {
        VideoInfo[] videos =
        [
            Info("a.mp4", 5000), Info("b.mp4", 3000), Info("c.avi", 100, VideoState.Convert),
            Info("d.mp4", 100, VideoState.AlreadySmall), Info("e.mp4", 100, VideoState.Hdr), Info("f.mp4", 0, VideoState.Unreadable),
        ];

        Assert.Equal(new ScanSummary(2, 1, 1, 2, 4000 + 2000), ScanSummary.Of(videos));
    }

    [Fact]
    public async Task ScanAsync_reports_counts_for_a_progress_bar()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg();
        dir.Write("a.mp4", new byte[10]);
        dir.Write("sub/b.mov", new byte[10]);
        var counts = new List<(int, int)>();
        var recorder = new SyncProgress<(int Done, int Total)>(c =>
        {
            lock (counts)
            {
                counts.Add(c);
            }
        });

        List<VideoInfo> videos = await VideoCompressor.ScanAsync(dir.Path, true, 6, null, CancellationToken.None, recorder);

        Assert.Equal(2, videos.Count);
        Assert.Equal((0, 2), counts[0]);
        Assert.Contains((2, 2), counts);
    }

    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}

public class CompressViewTests
{
    [Theory]
    [InlineData(0, "0 MB")]
    [InlineData(19_525_949, "19 MB")]
    [InlineData(900_000_000, "858 MB")]
    [InlineData(13_314_398_618, "12.4 GB")]
    public void SizeText_uses_megabytes_below_a_gigabyte(long bytes, string expected) =>
        Assert.Equal(expected, Wording.SizeText(bytes));

    [Fact]
    public async Task The_result_names_the_list_its_records_went_to()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg { OutputBytes = 700 };
        string library = dir.Combine("library");
        Directory.CreateDirectory(library);

        CompressionResult result = await CompressionRun.RunAsync([], dir.Path, library, "libx265", fast: true, null, CancellationToken.None);

        Assert.Equal(Path.Combine(library, VideoCompressor.CompressedListFileName), result.RecordList);
    }
}
