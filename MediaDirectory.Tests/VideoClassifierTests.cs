using System.ComponentModel;

namespace MediaDirectory.Tests;

[Collection(FfmpegSeamCollection.Name)]
public sealed class VideoClassifierTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly Func<IReadOnlyList<string>, CancellationToken, Task<string>> _probe = VideoCompressor.ProbeOutput;
    private readonly Func<IReadOnlyList<string>, CancellationToken, Task<byte[]?>> _ffmpeg = VideoSimilarity.FfmpegOutput;
    private readonly Func<bool> _tool = NearDuplicateSearch.VideoToolAvailable;
    private readonly List<string> _positions = [];

    public void Dispose()
    {
        VideoCompressor.ProbeOutput = _probe;
        VideoSimilarity.FfmpegOutput = _ffmpeg;
        NearDuplicateSearch.VideoToolAvailable = _tool;
        _folder.Dispose();
    }

    [Theory]
    [InlineData("null-20240512-WA0003.mp4", true)]
    [InlineData("NULL-20240512-wa0003.mp4", true)]
    [InlineData("VID-20240512-WA0003.mp4", false)]
    [InlineData("null-20240512.mp4", false)]
    public void The_name_of_WhatsApps_own_promotions_is_enough(string name, bool promotion)
    {
        Assert.Equal(promotion, VideoClassifier.PromotionReason(name, null) is not null);
    }

    [Theory]
    [InlineData("VID-20250212-WA0000.mp4", 1080, 1080, true)]
    [InlineData("VID-20250212-WA0000.mp4", 720, 720, false)]
    [InlineData("VID-20250212-WA0000.mp4", 1080, 1920, false)]
    [InlineData("VID_20250212_103559.mp4", 1080, 1080, false)] // the person's own camera
    public void Only_square_1080_videos_from_WhatsApp_are_promotions(string name, int width, int height, bool promotion)
    {
        Assert.Equal(promotion, VideoClassifier.PromotionReason(name, new(width, height, 0)) is not null);
    }

    [Theory]
    [InlineData("VID-20250212-WA0000.mp4", 20, true)]
    [InlineData("VID-20250212-WA0000.mp4", 19, false)]
    [InlineData("VID_20250212_103559.mp4", 300, false)]
    public void Text_makes_a_WhatsApp_video_doubtful(string name, int characters, bool doubtful)
    {
        Assert.Equal(doubtful, VideoClassifier.ReviewReason(name, new(480, 848, characters)) is not null);
    }

    [Fact]
    public void A_video_that_was_not_read_is_not_doubtful() =>
        Assert.Null(VideoClassifier.ReviewReason("VID-20250212-WA0000.mp4", null));

    [Theory]
    [InlineData(0, 90, 30, 30)]
    [InlineData(0, 0, 90, 0)] // a sign that passes by in one frame
    public async Task The_middle_frame_counts(int first, int second, int third, int expected)
    {
        Fake(480, 848, [[1], [2], [3]]);
        int[] texts = [first, second, third];

        VideoContent? content = await VideoClassifier.ReadAsync(Video(), frame => Task.FromResult<int?>(texts[frame[0] - 1]));

        Assert.Equal(new VideoContent(480, 848, expected), content);
        Assert.Equal(["1", "5", "7"], _positions);
    }

    [Fact]
    public async Task Frames_that_cannot_be_read_have_no_text()
    {
        Fake(480, 848, [null, [], [3]]);

        VideoContent? content = await VideoClassifier.ReadAsync(Video(), _ => Task.FromResult<int?>(50));

        Assert.Equal(0, content!.TextCharacters);
    }

    [Theory]
    [InlineData(1080, 1080, true)]
    [InlineData(480, 848, false)]
    public async Task The_text_is_not_read_when_the_shape_is_enough(int width, int height, bool withReader)
    {
        Fake(width, height, []);

        VideoContent? content = await VideoClassifier.ReadAsync(Video(),
            withReader ? _ => throw new InvalidOperationException("not needed") : null);

        Assert.Equal(new VideoContent(width, height, 0), content);
        Assert.Empty(_positions);
    }

    [Fact]
    public async Task A_video_that_cannot_be_read_is_left_to_its_date()
    {
        VideoCompressor.ProbeOutput = (_, _) => Task.FromResult("not json");
        Assert.Null(await VideoClassifier.ReadAsync(Video(), null));

        VideoCompressor.ProbeOutput = (_, _) => throw new Win32Exception(2);
        Assert.Null(await VideoClassifier.ReadAsync(Video(), null));

        Assert.Null(await VideoClassifier.ReadAsync(_folder.Combine("gone.mp4"), null));
    }

    [Fact]
    public async Task Without_ffmpeg_only_the_name_sorts_a_promotion_and_the_summary_says_so()
    {
        NearDuplicateSearch.VideoToolAvailable = () => false;
        VideoCompressor.ProbeOutput = (_, _) => throw new InvalidOperationException("must not run without ffmpeg");
        _folder.Write("null-20240512-WA0003.mp4", "promotion");
        _folder.Write("VID-20240513-WA0004.mp4", "other");

        OrganizeSummary summary = await Sort(useClassifier: true);

        Assert.True(File.Exists(_folder.Combine("_memes_and_flyers/null-20240512-WA0003.mp4")));
        Assert.True(File.Exists(_folder.Combine("2024-05-13/VID-20240513-WA0004.mp4")));
        Assert.Equal(1, summary.Classified);
        Assert.True(summary.VideosNotChecked);
        Assert.Contains(SortReport.Notes(summary, preview: false), n => n.Contains("ffmpeg was not found"));
    }

    [Fact]
    public async Task With_the_classifier_off_videos_go_by_date()
    {
        NearDuplicateSearch.VideoToolAvailable = () => throw new InvalidOperationException("not asked");
        _folder.Write("null-20240512-WA0003.mp4", "promotion");

        OrganizeSummary summary = await Sort(useClassifier: false);

        Assert.True(File.Exists(_folder.Combine("2024-05-12/null-20240512-WA0003.mp4")));
        Assert.False(summary.VideosNotChecked);
    }

    [Theory]
    [InlineData("null-20240512-WA0003.mp4")]
    [InlineData("VID_20240512_103559.mp4")]
    public async Task Ffmpeg_is_not_missed_when_no_video_needs_it(string name)
    {
        NearDuplicateSearch.VideoToolAvailable = () => false;
        _folder.Write(name, "video");

        Assert.False((await Sort(useClassifier: true)).VideosNotChecked);
    }

    private Task<OrganizeSummary> Sort(bool useClassifier) =>
        MediaOrganizer.RunAsync(new OrganizeOptions(_folder.Path, null, DetectDuplicates: false, FlagSuspicious: true, UseClassifier: useClassifier), null);

    private string Video() => _folder.Write("VID-20250212-WA0000.mp4", "video");

    private void Fake(int width, int height, byte[]?[] frames)
    {
        VideoCompressor.ProbeOutput = (_, _) => Task.FromResult(
            $$$"""{"streams":[{"codec_type":"video","codec_name":"h264","width":{{{width}}},"height":{{{height}}},"r_frame_rate":"30/1","avg_frame_rate":"30/1"}],"format":{"duration":"10"}}""");
        VideoSimilarity.FfmpegOutput = (arguments, _) =>
        {
            _positions.Add(arguments[3]);
            return Task.FromResult(frames[_positions.Count - 1]);
        };
    }
}
