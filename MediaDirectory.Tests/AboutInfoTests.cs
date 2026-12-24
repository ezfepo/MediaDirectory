namespace MediaDirectory.Tests;

public class AboutInfoTests
{
    [Fact]
    public void The_about_line_names_the_version_the_build_date_and_dotnet() =>
        Assert.Equal("Media Directory 1.0.0, built 2026-12-23, .NET 10.0.1",
            AboutInfo.Line("1.0.0", new DateTime(2026, 12, 23, 18, 0, 0), new Version(10, 0, 1)));

    [Fact]
    public void The_app_version_comes_from_the_project() => Assert.Equal("1.0.0", AboutInfo.Version);

    [Theory]
    [InlineData("ffmpeg version 7.1-essentials_build-www.gyan.dev Copyright (c) 2000-2024 the FFmpeg developers\r\nbuilt with gcc", "7.1")]
    [InlineData("ffmpeg version N-118000-g1234\n", "N-118000-g1234")]
    [InlineData("ffmpeg version 6.0", "6.0")]
    [InlineData("'ffmpeg' is not recognized", null)]
    [InlineData("", null)]
    public void The_ffmpeg_version_is_read_from_its_first_line(string output, string? expected) =>
        Assert.Equal(expected, AboutInfo.FfmpegVersion(output));

    [Fact]
    public void Ffmpeg_is_found_in_the_first_folder_of_the_path_that_has_it()
    {
        using var dir = new TempFolder();
        string first = dir.Write("one/ffmpeg.exe", "x");
        dir.Write("two/ffmpeg.exe", "x");
        string path = $"{dir.Combine("none")};\"{dir.Combine("one")}\";;{dir.Combine("two")}";

        Assert.Equal(Path.GetFullPath(first), Path.GetFullPath(AboutInfo.FindFfmpeg(path)!));
        Assert.Null(AboutInfo.FindFfmpeg(dir.Combine("none")));
        Assert.Null(AboutInfo.FindFfmpeg(null));
    }

    [Fact]
    public void The_advice_says_where_ffmpeg_is_and_what_to_change()
    {
        string launcher = AboutInfo.FfmpegAdvice(@"C:\ProgramData\chocolatey\bin\ffmpeg.exe");
        Assert.Contains("choco uninstall ffmpeg", launcher);
        Assert.Contains(FfmpegInstaller.Command, launcher);

        string direct = AboutInfo.FfmpegAdvice(@"C:\Tools\ffmpeg\bin\ffmpeg.exe");
        Assert.Contains(@"C:\Tools\ffmpeg\bin\ffmpeg.exe", direct);
        Assert.Contains("Nothing to change", direct);

        Assert.Contains(FfmpegInstaller.Command, AboutInfo.FfmpegAdvice(null));
    }
}
