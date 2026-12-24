namespace MediaDirectory.Tests;

[Collection(FfmpegSeamCollection.Name)]
public sealed class GpuFramesTests : IDisposable
{
    private const int Size = VideoFingerprint.FrameSide * VideoFingerprint.FrameSide;

    private readonly Func<string, double, CancellationToken, Task<byte[]?>> _processor = VideoSimilarity.FrameGrabber;
    private readonly Func<string, double, CancellationToken, Task<byte[]?>> _card = VideoSimilarity.GpuFrameGrabber;
    private readonly TimeSpan _saveEvery = VideoSimilarity.SaveEvery;
    private int _processorReads;
    private int _cardReads;

    public void Dispose()
    {
        VideoSimilarity.FrameGrabber = _processor;
        VideoSimilarity.GpuFrameGrabber = _card;
        VideoSimilarity.SaveEvery = _saveEvery;
    }

    private void Fake(Func<byte[]?> processor, Func<byte[]?> card)
    {
        VideoSimilarity.FrameGrabber = (_, _, _) =>
        {
            Interlocked.Increment(ref _processorReads);
            return Task.FromResult(processor());
        };
        VideoSimilarity.GpuFrameGrabber = (_, _, _) =>
        {
            Interlocked.Increment(ref _cardReads);
            return Task.FromResult(card());
        };
    }

    private static byte[] Gray(byte value) => [.. Enumerable.Repeat(value, Size)];

    private static VideoInfo Video(string codec = "hevc", string pixFmt = "yuv420p") =>
        VideoCompressor.ParseProbe(FakeFfmpeg.ProbeJson(10, codec, pixFmt: pixFmt), @"C:\videos\clip.mp4", 100_000_000, 6);

    private static async Task<byte[]?> Read(GpuFrames gpu, int times)
    {
        byte[]? last = null;
        for (int i = 0; i < times; i++)
        {
            last = await gpu.GrabAsync(Video(), 1, CancellationToken.None);
        }

        return last;
    }

    [Theory]
    [InlineData("hevc", "yuv420p", true)]
    [InlineData("hevc", "yuv420p10le", false)]
    [InlineData("h264", "yuv420p", false)]
    public void Only_8_bit_h265_is_read_by_the_card(string codec, string pixFmt, bool expected) =>
        Assert.Equal(expected, GpuFrames.Suits(Video(codec, pixFmt)));

    [Fact]
    public async Task H264_never_reaches_the_card()
    {
        Fake(() => Gray(1), () => Gray(1));

        await new GpuFrames().GrabAsync(Video("h264"), 1, CancellationToken.None);

        Assert.Equal((1, 0), (_processorReads, _cardReads));
    }

    [Fact]
    public async Task The_card_is_trusted_after_enough_identical_frames()
    {
        Fake(() => Gray(1), () => Gray(1));

        await Read(new GpuFrames(), GpuFrames.FramesToCheck + 5);

        Assert.Equal((GpuFrames.FramesToCheck, GpuFrames.FramesToCheck + 5), (_processorReads, _cardReads));
    }

    [Fact]
    public async Task One_different_frame_turns_the_card_off_and_the_processors_frame_is_used()
    {
        Fake(() => Gray(1), () => Gray(2));
        var gpu = new GpuFrames();

        Assert.Equal(Gray(1), await Read(gpu, 4));

        Assert.True(gpu.IsOff);
        Assert.Equal((4, 1), (_processorReads, _cardReads));
    }

    [Fact]
    public async Task A_card_that_does_not_work_is_given_up()
    {
        Fake(() => Gray(1), () => null);
        var gpu = new GpuFrames();

        Assert.Equal(Gray(1), await Read(gpu, 10));

        Assert.True(gpu.IsOff);
        Assert.Equal((10, GpuFrames.FailuresToGiveUp), (_processorReads, _cardReads));
    }

    [Fact]
    public async Task A_trusted_card_that_misses_frames_is_replaced_for_those_only()
    {
        bool works = true;
        Fake(() => Gray(1), () => works ? Gray(1) : []);
        var gpu = new GpuFrames();
        await Read(gpu, GpuFrames.FramesToCheck);

        works = false;
        Assert.Equal(Gray(1), await Read(gpu, 5));

        Assert.False(gpu.IsOff);
    }

    [Fact]
    public void Remembered_videos_do_not_count_for_the_time_left()
    {
        var progress = new ScanProgress(ScanStage.ReadingVideos, 4510, 11710, Remembered: 4410);

        Assert.Equal(TimeSpan.FromSeconds(7200), progress.Remaining(TimeSpan.FromSeconds(100)));
        Assert.Null(new ScanProgress(ScanStage.ReadingVideos, 4410, 11710, 4410).Remaining(TimeSpan.FromSeconds(100)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // past the end of the picture ffmpeg succeeds and writes nothing
    public async Task A_broken_video_says_nothing_about_the_card(bool empty)
    {
        byte[]? nothing = empty ? [] : null;
        Fake(() => nothing, () => nothing);
        var gpu = new GpuFrames();

        Assert.Equal(nothing, await Read(gpu, 10));

        Assert.False(gpu.IsOff);
    }

    [Fact]
    public void The_card_only_changes_how_the_frame_is_decoded()
    {
        List<string> processor = VideoSimilarity.FrameArguments("clip.mp4", 1.5, gpu: false);
        List<string> card = VideoSimilarity.FrameArguments("clip.mp4", 1.5, gpu: true);

        Assert.DoesNotContain("-hwaccel", processor);
        Assert.Contains("d3d11va", card);
        Assert.True(card.IndexOf("-hwaccel") < card.IndexOf("-i"));
        string filter = processor[processor.IndexOf("-vf") + 1];
        Assert.Equal("hwdownload,format=nv12," + filter, card[card.IndexOf("-vf") + 1]);
    }

    [Fact]
    public async Task What_was_read_is_saved_during_the_search()
    {
        using var dir = new TempFolder();
        for (int i = 0; i < 12; i++)
        {
            dir.Write($"2020/VID_{i:0000}.mp4", new byte[1000 + i]);
        }

        using var fake = new FakeFfmpeg();
        string cache = dir.Combine(VideoSimilarity.CacheFileName);
        bool savedMeanwhile = false;
        int frames = 0;
        Fake(() =>
        {
            // Four videos of three frames are read at a time, so by the 13th frame one has ended and its save is on the way:
            // waiting for it here keeps the search from ending first, as it could with frames that take no time.
            if (Interlocked.Increment(ref frames) > 12 && SpinWait.SpinUntil(() => File.Exists(cache), TimeSpan.FromSeconds(10)))
            {
                savedMeanwhile = true;
            }

            return Gray(1);
        }, () => null);
        VideoSimilarity.SaveEvery = TimeSpan.Zero;

        await VideoSimilarity.RunAsync(new VideoSimilarOptions(dir.Path, MoveCopies: false), null);

        Assert.True(savedMeanwhile);
        Assert.Equal(13, File.ReadAllLines(cache).Length);
        Assert.False(File.Exists(cache + ".tmp"));
    }
}
