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
        string summary = File.ReadAllText(dir.Combine("_picturedirectory-progress.txt"));
        Assert.Contains("Pictures read: 2", summary);
        Assert.Contains("Lesser copies found: 1", summary);
        Assert.Contains("Moved: 0", summary);
        Assert.DoesNotContain("Videos", summary);

        Assert.Equal(0, RunProgram("--dir", dir.Path, "--similar", "--move-similar"));
        Assert.False(File.Exists(small));
        Assert.True(File.Exists(big));
        Assert.True(File.Exists(dir.Combine(SimilarFinder.SimilarFolder, "IMG-20200101-WA0001.jpg")));
        Assert.Contains("Moved: 1", File.ReadAllText(dir.Combine("_picturedirectory-progress.txt")));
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
