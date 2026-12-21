using System.Drawing;
using System.Drawing.Imaging;

namespace MediaDirectory.Tests;

/// <summary>Uses the ffmpeg seams, so it shares their collection and does not run in parallel with them.</summary>
[Collection(FfmpegSeamCollection.Name)]
public sealed class NearDuplicateSearchTests : IDisposable
{
    private readonly Func<bool> _toolAvailable = NearDuplicateSearch.VideoToolAvailable;
    private readonly Func<string, double, CancellationToken, Task<byte[]?>> _frameGrabber = VideoSimilarity.FrameGrabber;

    public void Dispose()
    {
        NearDuplicateSearch.VideoToolAvailable = _toolAvailable;
        VideoSimilarity.FrameGrabber = _frameGrabber;
    }

    private sealed class Recorder : IProgress<ScanProgress>
    {
        public List<ScanProgress> Reports { get; } = [];

        public void Report(ScanProgress value)
        {
            lock (Reports)
            {
                Reports.Add(value);
            }
        }
    }

    private static void Picture(string path, int width, int height)
    {
        using var bitmap = new Bitmap(width, height);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Black);
            g.FillRectangle(Brushes.White, 0, 0, width / 2, height / 3);
            g.FillRectangle(Brushes.Gray, width / 2, height / 3, width / 2, height / 3);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        bitmap.Save(path, ImageFormat.Jpeg);
    }

    private static byte[] Frame()
    {
        int side = VideoFingerprint.FrameSide;
        var frame = new byte[side * side];
        for (int y = 0; y < side; y++)
        {
            for (int x = 0; x < side; x++)
            {
                frame[y * side + x] = x < 36 && y < 24 ? (byte)230 : x >= 36 && y is >= 24 and < 48 ? (byte)120 : (byte)10;
            }
        }

        return frame;
    }

    /// <summary>A camera photo with its WhatsApp copy, and a camera video with its WhatsApp copy (through the fakes).</summary>
    private static (string SmallPicture, string SmallVideo) Library(TempFolder dir, FakeFfmpeg fake)
    {
        Picture(dir.Combine("2020/IMG_0412.jpg"), 1600, 1200);
        string smallPicture = dir.Combine("2020/IMG-20200101-WA0001.jpg");
        Picture(smallPicture, 400, 300);

        string big = dir.Write("2020/VID_0001.mp4", new byte[4000]);
        string smallVideo = dir.Write("2020/VID-20200101-WA0001.mp4", new byte[500]);
        fake.Probes[big] = FakeFfmpeg.ProbeJson(30, width: 1920, height: 1080);
        fake.Probes[smallVideo] = FakeFfmpeg.ProbeJson(30, width: 848, height: 480);
        VideoSimilarity.FrameGrabber = (_, _, _) => Task.FromResult<byte[]?>(Frame());
        NearDuplicateSearch.VideoToolAvailable = () => true;
        return (smallPicture, smallVideo);
    }

    [Fact]
    public async Task Pictures_only_finds_the_picture_copy_reports_progress_and_moves_nothing()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg();
        (string smallPicture, string smallVideo) = Library(dir, fake);
        var progress = new Recorder();

        NearDuplicateResult result = await NearDuplicateSearch.RunAsync(new NearDuplicateRequest(dir.Path, NearDuplicateMedia.Pictures), progress);

        SimilarCandidate copy = Assert.Single(result.Candidates);
        Assert.Equal(smallPicture, copy.CopyPath);
        Assert.False(copy.IsVideo);
        Assert.Equal((2, 0, false), (result.PicturesScanned, result.VideosScanned, result.VideosSkipped));
        Assert.Equal([dir.Combine("_similar-report.csv")], result.Reports);
        Assert.True(File.Exists(smallPicture));
        Assert.True(File.Exists(smallVideo));
        Assert.False(Directory.Exists(dir.Combine(SimilarFinder.SimilarFolder)));

        Assert.Equal(new ScanProgress(ScanStage.ReadingPictures, 0, 2), progress.Reports[0]);
        Assert.Contains(new ScanProgress(ScanStage.ReadingPictures, 2, 2), progress.Reports);
        Assert.Equal(ScanStage.ComparingPictures, progress.Reports[^1].Stage);
        Assert.DoesNotContain(progress.Reports, p => p.Stage is ScanStage.ReadingVideos or ScanStage.ComparingVideos);
    }

    [Fact]
    public async Task Both_finds_pictures_and_videos_and_writes_both_reports()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg();
        (string smallPicture, string smallVideo) = Library(dir, fake);
        var progress = new Recorder();

        NearDuplicateResult result = await NearDuplicateSearch.RunAsync(new NearDuplicateRequest(dir.Path, NearDuplicateMedia.Both), progress);

        Assert.Equal((1, 1), (result.PictureCopies, result.VideoCopies));
        Assert.Equal(smallPicture, result.Candidates.Single(c => !c.IsVideo).CopyPath);
        Assert.Equal(smallVideo, result.Candidates.Single(c => c.IsVideo).CopyPath);
        Assert.Equal((2, 2), (result.PicturesScanned, result.VideosScanned));
        Assert.Equal([dir.Combine("_similar-report.csv"), dir.Combine(VideoSimilarity.ReportFileName)], result.Reports);
        Assert.Contains(new ScanProgress(ScanStage.ReadingVideos, 2, 2), progress.Reports);
        Assert.Equal(ScanStage.ComparingVideos, progress.Reports[^1].Stage);
        Assert.True(File.Exists(smallVideo));
    }

    [Fact]
    public async Task Videos_only_reads_no_pictures()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg();
        (_, string smallVideo) = Library(dir, fake);

        NearDuplicateResult result = await NearDuplicateSearch.RunAsync(new NearDuplicateRequest(dir.Path, NearDuplicateMedia.Videos), null);

        Assert.Equal(smallVideo, Assert.Single(result.Candidates).CopyPath);
        Assert.Equal(0, result.PicturesScanned);
        Assert.False(File.Exists(dir.Combine("_similar-report.csv")));
    }

    [Fact]
    public async Task Without_ffmpeg_videos_are_skipped_and_pictures_still_searched()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg();
        Library(dir, fake);
        NearDuplicateSearch.VideoToolAvailable = () => false;

        NearDuplicateResult result = await NearDuplicateSearch.RunAsync(new NearDuplicateRequest(dir.Path, NearDuplicateMedia.Both), null);

        Assert.True(result.VideosSkipped);
        Assert.Equal((1, 0, 0), (result.PictureCopies, result.VideoCopies, result.VideosScanned));
        Assert.Equal("1 lesser copy among 2 pictures", NearDuplicateSearch.Describe(result, NearDuplicateMedia.Both));
    }

    [Fact]
    public async Task A_cancelled_search_throws_and_moves_nothing()
    {
        using var dir = new TempFolder();
        using var fake = new FakeFfmpeg();
        (string smallPicture, _) = Library(dir, fake);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            NearDuplicateSearch.RunAsync(new NearDuplicateRequest(dir.Path, NearDuplicateMedia.Both), null, cancellation.Token));
        Assert.True(File.Exists(smallPicture));
    }

    [Theory]
    [InlineData("Pictures", 0, "No lesser copies among 120 pictures")]
    [InlineData("Videos", 1, "1 lesser copy among 1 video")]
    [InlineData("Both", 4, "4 lesser copies among 120 pictures and 1 video")]
    public void Describe_names_what_was_read(string mediaName, int copies, string expected)
    {
        NearDuplicateMedia media = Enum.Parse<NearDuplicateMedia>(mediaName);
        var candidate = new SimilarCandidate("a.jpg", "b.jpg", 2, 10, 5, 100, 100, 50, 50, IsVideo: false);
        var result = new NearDuplicateResult([.. Enumerable.Repeat(candidate, copies)],
            media == NearDuplicateMedia.Videos ? 0 : 120, media == NearDuplicateMedia.Pictures ? 0 : 1, 0, false, []);

        Assert.Equal(expected, NearDuplicateSearch.Describe(result, media));
    }
}

public class NearDuplicatesViewTests
{
    [Theory]
    [InlineData(100, "1 KB")]
    [InlineData(48_000, "47 KB")]
    [InlineData(1_048_576, "1.0 MB")]
    [InlineData(3_300_000, "3.1 MB")]
    public void FileSize_uses_kilobytes_below_a_megabyte(long bytes, string expected) =>
        Assert.Equal(expected, NearDuplicatesView.FileSize(bytes));
}
