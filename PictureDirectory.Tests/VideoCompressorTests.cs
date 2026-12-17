namespace PictureDirectory.Tests;

public class VideoCompressorTests
{
    [Theory]
    [InlineData(1920, 1080, 30, 6, 6000)] // 1080p keeps the base rate
    [InlineData(1080, 1920, 30, 6, 6000)] // portrait: short side decides
    [InlineData(3840, 2160, 30, 6, 16000)] // 4K
    [InlineData(2560, 1440, 30, 6, 10000)]
    [InlineData(1280, 720, 30, 6, 3000)]
    [InlineData(640, 480, 30, 6, 1800)]
    [InlineData(1920, 1080, 60, 6, 9000)] // slow motion needs 1.5x
    [InlineData(1920, 1080, 49.9, 6, 6000)]
    [InlineData(1920, 1080, 30, 4, 4000)]
    public void TargetKbps_scales_with_resolution_and_frame_rate(int w, int h, double fps, double mbps, int expected) =>
        Assert.Equal(expected, VideoCompressor.TargetKbps(w, h, fps, mbps));

    private static VideoInfo Video(long estimated, string path = "a.mp4", VideoState state = VideoState.Candidate, long size = 1000, double seconds = 10) =>
        new(path, size, 1920, 1080, seconds, 30, 30, "aac", 6000, estimated, state);

    [Fact]
    public void RequiredSpace_is_zero_for_nothing_and_otherwise_sums_plus_the_largest_and_a_spare()
    {
        Assert.Equal(0, VideoCompressor.RequiredSpace([]));

        long one = VideoCompressor.RequiredSpace([Video(100)]);
        long two = VideoCompressor.RequiredSpace([Video(100), Video(300)]);

        Assert.Equal(one - 200 + 700, two); // sum 400 + largest 300 versus 100 + 100
        Assert.True(one > 200);
    }

    [Fact]
    public void VideoInfo_computes_bitrate_and_saving()
    {
        Assert.Equal(8, Video(100, size: 1_000_000, seconds: 1).Mbps, precision: 6);
        Assert.Equal(0, Video(100, seconds: 0).Mbps);
        Assert.Equal(900, Video(100, size: 1000).EstimatedSaving);
        Assert.Equal(0, Video(100, state: VideoState.AlreadySmall).EstimatedSaving);
    }

    [Fact]
    public void FindVideos_lists_videos_and_skips_originals_and_temporary_files()
    {
        using var dir = new TempFolder();
        string keep = dir.Write("a.mp4", "x");
        string sub = dir.Write("sub/b.MOV", "x");
        dir.Write("notes.txt", "x");
        dir.Write($"{VideoCompressor.OriginalsFolder}/old.mp4", "x");

        string[] top = VideoCompressor.FindVideos(dir.Path, includeSubfolders: false).ToArray();
        string[] all = VideoCompressor.FindVideos(dir.Path, includeSubfolders: true).OrderBy(f => f).ToArray();

        Assert.Equal([keep], top);
        Assert.Equal(new[] { keep, sub }.OrderBy(f => f).ToArray(), all);
    }

    [Fact]
    public void FindOriginal_looks_in_the_originals_folder_of_every_folder_above()
    {
        using var dir = new TempFolder();
        string video = dir.Write("2024/trip/clip.mp4", "small");
        Assert.Null(VideoCompressor.FindOriginal(video));

        string same = dir.Write($"{VideoCompressor.OriginalsFolder}/2024/trip/clip.mp4", "big");
        Assert.Equal(same, VideoCompressor.FindOriginal(video));

        File.Delete(same);
        string avi = dir.Write($"{VideoCompressor.OriginalsFolder}/2024/trip/clip.avi", "big");
        Assert.Equal(avi, VideoCompressor.FindOriginal(video));
    }

    [Fact]
    public void IsToolAvailable_never_throws_when_ffmpeg_is_missing() =>
        _ = VideoCompressor.IsToolAvailable();
}
