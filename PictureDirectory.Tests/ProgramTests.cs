using System.Reflection;

namespace PictureDirectory.Tests;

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
        string report = File.ReadAllText(dir.Combine("_picturedirectory-progress.txt"));
        Assert.Contains("Moved to date folders: 1", report);
        Assert.Contains("Doubtful: 1", report);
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
}
