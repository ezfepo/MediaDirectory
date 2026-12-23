using System.Reflection;

namespace MediaDirectory.Tests;

/// <summary>Headless runs take the operation lock, so they share a collection with the other headless tests.</summary>
[Collection(FfmpegSeamCollection.Name)]
public class ProgramTests
{
    // Program.Main is private; with arguments it runs headless and never opens a window.
    private static int RunProgram(params string[] args) =>
        (int)typeof(Program).GetMethod("Main", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [args])!;

    [Fact]
    public void A_missing_or_absent_folder_is_a_usage_error()
    {
        using var dir = new TempFolder();

        Assert.Equal(2, RunProgram("--no-classifier"));
        Assert.Equal(2, RunProgram("--dir", dir.Combine("missing")));
    }

    [Fact]
    public void Headless_run_sorts_files_and_writes_the_summary()
    {
        using var dir = new TempFolder();
        dir.WriteJpeg("p.jpg", 4032, 3024, "Canon", "EOS", "2019:03:04 10:00:00");
        dir.WriteJpeg("Screenshot_1.png", 4032, 3024, "Canon", "EOS");

        int code = RunProgram("--dir", dir.Path, "--no-classifier", "--no-duplicates");

        Assert.Equal(0, code);
        Assert.True(File.Exists(dir.Combine("2019-03-04", "p.jpg")));
        Assert.True(File.Exists(dir.Combine(MediaOrganizer.ReviewFolder, "Screenshot_1.png")));
        string report = File.ReadAllText(dir.Combine("_mediadirectory-progress.txt"));
        Assert.Contains("Moved to date folders: 1", report);
        Assert.Contains("Doubtful: 1", report);
    }

    private static void Scene(string path, int width, int height)
    {
        using var bitmap = new System.Drawing.Bitmap(width, height);
        using (var g = System.Drawing.Graphics.FromImage(bitmap))
        {
            g.Clear(System.Drawing.Color.Black);
            g.FillRectangle(System.Drawing.Brushes.White, 0, 0, width / 2, height / 3);
            g.FillRectangle(System.Drawing.Brushes.Gray, width / 2, height / 3, width / 2, height / 3);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Jpeg);
    }

    [Fact]
    public void Headless_similar_only_reports_unless_asked_to_move()
    {
        using var dir = new TempFolder();
        string big = dir.Combine("2020", "IMG_0412.jpg");
        string small = dir.Combine("2020", "IMG-20200101-WA0001.jpg");
        Scene(big, 1600, 1200);
        Scene(small, 400, 300);

        Assert.Equal(0, RunProgram("--dir", dir.Path, "--similar"));
        Assert.True(File.Exists(small));
        Assert.True(File.Exists(dir.Combine("_similar-report.csv")));
        string summary = File.ReadAllText(dir.Combine("_mediadirectory-progress.txt"));
        Assert.Contains("Pictures read: 2", summary);
        Assert.Contains("Lesser copies found: 1", summary);
        Assert.Contains("Moved: 0", summary);
        Assert.DoesNotContain("Videos", summary);

        Assert.Equal(0, RunProgram("--dir", dir.Path, "--similar", "--move-similar"));
        Assert.False(File.Exists(small));
        Assert.True(File.Exists(big));
        Assert.True(File.Exists(dir.Combine(SimilarFinder.SimilarFolder, "IMG-20200101-WA0001.jpg")));
        Assert.Contains("Moved: 1", File.ReadAllText(dir.Combine("_mediadirectory-progress.txt")));
    }

    [Fact]
    public void Headless_options_are_honored()
    {
        using var dir = new TempFolder();
        dir.WriteJpeg("p.jpg", 4032, 3024, "Canon", "EOS", "2019:03:04 10:00:00");
        dir.WriteJpeg("Screenshot_1.png", 4032, 3024, "Canon", "EOS");

        RunProgram("--dir", dir.Path, "--no-classifier", "--no-duplicates", "--no-review", "--group-by-month");

        Assert.True(File.Exists(dir.Combine("2019-03", "2019-03-04", "p.jpg")));
        Assert.Equal(0, Directory.Exists(dir.Combine(MediaOrganizer.ReviewFolder)) ? 1 : 0);
    }

    [Fact]
    public void A_progress_file_that_cannot_be_written_does_not_fail_a_finished_sort()
    {
        using var dir = new TempFolder();
        string progress = dir.Write("_mediadirectory-progress.txt", "");
        dir.WriteJpeg("p.jpg", 4032, 3024, "Canon", "EOS", "2019:03:04 10:00:00");
        int code;
        using (new FileStream(progress, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) // another run writing it
        {
            code = RunProgram("--dir", dir.Path, "--no-classifier", "--no-duplicates");
        }

        Assert.Equal(0, code);
        Assert.True(File.Exists(dir.Combine("2019-03-04", "p.jpg")));
    }

    [Fact]
    public void WriteProgress_waits_for_a_short_lock_and_adds_when_asked()
    {
        using var dir = new TempFolder();
        string progress = dir.Write("_mediadirectory-progress.txt", "first");
        var holder = new FileStream(progress, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        _ = Task.Delay(150).ContinueWith(_ => holder.Dispose());

        Program.WriteProgress(progress, " second", append: true);

        Assert.Equal("first second", File.ReadAllText(progress));
    }

    [Fact]
    public void A_headless_run_that_cannot_use_the_lock_says_so_in_its_summary_and_its_error()
    {
        using var dir = new TempFolder();
        dir.WriteJpeg("p.jpg", 4032, 3024, "Canon", "EOS", "2019:03:04 10:00:00");
        string lockFile = OperationGate.DefaultLockPath;
        Directory.CreateDirectory(Path.GetDirectoryName(lockFile)!);
        File.WriteAllText(lockFile, "");
        File.SetAttributes(lockFile, FileAttributes.ReadOnly);
        try
        {
            Assert.Equal(0, RunProgram("--dir", dir.Path, "--no-classifier", "--no-duplicates"));
            Assert.Contains("Warning: The lock file", File.ReadAllText(dir.Combine("_mediadirectory-progress.txt")));

            dir.WriteJpeg("q.jpg", 4032, 3024, "Canon", "EOS", "2019:03:05 10:00:00");
            using (new FileStream(dir.Combine(MediaOrganizer.LogFileName), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Equal(1, RunProgram("--dir", dir.Path, "--no-classifier", "--no-duplicates"));
            }

            string report = File.ReadAllText(dir.Combine("_mediadirectory-progress.txt"));
            Assert.Contains("ERROR:", report);
            Assert.Contains("Warning: The lock file", report[report.IndexOf("ERROR:", StringComparison.Ordinal)..]);
        }
        finally
        {
            File.SetAttributes(lockFile, FileAttributes.Normal);
        }
    }

    [Fact]
    public void A_sort_stopped_by_its_log_does_not_report_success()
    {
        Assert.Equal(0, Program.ExitCode(new OrganizeSummary { Dated = 3 }));
        Assert.Equal(1, Program.ExitCode(new OrganizeSummary { Dated = 3, LogFailed = "disk full" }));
    }

    [Fact]
    public void A_headless_run_waits_its_turn_while_another_operation_runs()
    {
        using var dir = new TempFolder();
        string photo = dir.WriteJpeg("p.jpg", 4032, 3024, "Canon", "EOS", "2019:03:04 10:00:00");
        using IDisposable? window = new OperationGate(OperationGate.DefaultLockPath).TryStart("A video compression", "Compress videos");
        Assert.NotNull(window);

        int code = RunProgram("--dir", dir.Path, "--no-classifier", "--no-duplicates");

        Assert.Equal(3, code);
        Assert.True(File.Exists(photo));
        Assert.Contains("BUSY: A video compression (Compress videos) is running in another Media Directory window",
            File.ReadAllText(dir.Combine("_mediadirectory-progress.txt")));
    }

    [Fact]
    public void A_busy_headless_run_keeps_the_progress_of_the_run_going_on_and_never_fails_on_it()
    {
        using var dir = new TempFolder();
        string progress = dir.Write("_mediadirectory-progress.txt", "Processing 3 of 10: a.jpg");
        using IDisposable? window = new OperationGate(OperationGate.DefaultLockPath).TryStart("A sort", "Sort new files");

        Assert.Equal(3, RunProgram("--dir", dir.Path, "--no-classifier"));
        Assert.StartsWith("Processing 3 of 10: a.jpg", File.ReadAllText(progress)); // added to, not written over

        using (new FileStream(progress, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) // being written right now
        {
            Assert.Equal(3, RunProgram("--dir", dir.Path, "--no-classifier"));
        }
    }

    [Fact]
    public void A_sort_that_fails_writes_the_error_and_returns_one()
    {
        using var dir = new TempFolder();
        dir.WriteJpeg("p.jpg", 4032, 3024, "Canon", "EOS", "2019:03:04 10:00:00");
        int code;
        using (new FileStream(dir.Combine(MediaOrganizer.LogFileName), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            code = RunProgram("--dir", dir.Path, "--no-classifier", "--no-duplicates");
        }

        Assert.Equal(1, code);
        Assert.Contains("ERROR:", File.ReadAllText(dir.Combine("_mediadirectory-progress.txt")));
        Assert.True(File.Exists(dir.Combine("p.jpg"))); // nothing moved without its log
    }

    [Fact]
    public void A_similar_search_that_fails_writes_the_error_and_returns_one()
    {
        using var dir = new TempFolder();
        Scene(dir.Combine("2020", "IMG_0412.jpg"), 1600, 1200);
        Scene(dir.Combine("2020", "IMG-20200101-WA0001.jpg"), 400, 300);
        int code;
        using (new FileStream(dir.Combine("_similar-report.csv"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            code = RunProgram("--dir", dir.Path, "--similar");
        }

        Assert.Equal(1, code);
        Assert.Contains("ERROR:", File.ReadAllText(dir.Combine("_mediadirectory-progress.txt")));
    }
}

/// <summary>Headless near-duplicate search of videos, through the ffmpeg seams.</summary>
[Collection(FfmpegSeamCollection.Name)]
public sealed class ProgramVideoTests : IDisposable
{
    private readonly Func<bool> _toolAvailable = NearDuplicateSearch.VideoToolAvailable;
    private readonly Func<string, double, CancellationToken, Task<byte[]?>> _frameGrabber = VideoSimilarity.FrameGrabber;

    public void Dispose()
    {
        NearDuplicateSearch.VideoToolAvailable = _toolAvailable;
        VideoSimilarity.FrameGrabber = _frameGrabber;
    }

    private static int RunProgram(params string[] args) =>
        (int)typeof(Program).GetMethod("Main", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [args])!;

    // A bright block over a grey band and a dark rest: clear contrast, the same in every frame.
    private static byte[] Frame()
    {
        int side = VideoFingerprint.FrameSide;
        var frame = new byte[side * side];
        for (int y = 0; y < side; y++)
        {
            for (int x = 0; x < side; x++)
            {
                frame[y * side + x] = (byte)(x < side / 2 && y < side / 3 ? 230 : y < 2 * side / 3 ? 128 : 20);
            }
        }

        return frame;
    }

    [Fact]
    public void Videos_are_skipped_and_said_so_without_ffmpeg()
    {
        using var dir = new TempFolder();
        dir.Write("2020/VID_0001.mp4", new byte[4000]);
        NearDuplicateSearch.VideoToolAvailable = () => false;

        Assert.Equal(0, RunProgram("--dir", dir.Path, "--similar", "--similar-videos"));

        Assert.Contains("Videos skipped: ffmpeg was not found.", File.ReadAllText(dir.Combine("_mediadirectory-progress.txt")));
    }

    [Fact]
    public void Videos_are_searched_and_reported_with_ffmpeg()
    {
        using var dir = new TempFolder();
        string big = dir.Write("2020/VID_0001.mp4", new byte[4000]);
        string small = dir.Write("2020/VID-20200101-WA0001.mp4", new byte[500]);
        using var fake = new FakeFfmpeg();
        fake.Probes[big] = FakeFfmpeg.ProbeJson(30, width: 1920, height: 1080);
        fake.Probes[small] = FakeFfmpeg.ProbeJson(30, width: 848, height: 480);
        NearDuplicateSearch.VideoToolAvailable = () => true;
        VideoSimilarity.FrameGrabber = (_, _, _) => Task.FromResult<byte[]?>(Frame());

        Assert.Equal(0, RunProgram("--dir", dir.Path, "--similar", "--similar-videos"));

        Assert.Contains("Videos read: 2; unreadable: 0; lesser copies: 1; moved: 0; errors: 0",
            File.ReadAllText(dir.Combine("_mediadirectory-progress.txt")));
        Assert.True(File.Exists(small));
        Assert.True(File.Exists(dir.Combine(VideoSimilarity.ReportFileName)));
    }
}
