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
    [InlineData("ffmpeg version 7.1-full_build-www.gyan.dev Copyright (c) 2000-2024 the FFmpeg developers\r\nbuilt with gcc", "7.1-full_build-www.gyan.dev")]
    [InlineData("ffmpeg version N-118000-g1234\n", "N-118000-g1234")]
    [InlineData("ffmpeg version 6.0", "6.0")]
    [InlineData("'ffmpeg' is not recognized", null)]
    [InlineData("", null)]
    public void The_ffmpeg_version_is_read_from_its_first_line(string output, string? expected) =>
        Assert.Equal(expected, AboutInfo.FfmpegVersion(output));
}
