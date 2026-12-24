using System.Diagnostics;
using System.Globalization;

namespace MediaDirectory;

/// <summary>What Settings › About shows: the app's version and build date, .NET, and the ffmpeg in use.</summary>
internal static class AboutInfo
{
    /// <summary>"1.0.0", from the project's Version.</summary>
    public static string Version =>
        typeof(AboutInfo).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "unknown";

    /// <summary>"Media Directory 1.0.0, built 2026-12-23, .NET 10.0.1".</summary>
    public static string Line(string version, DateTime built, Version dotnet) =>
        $"Media Directory {version}, built {built.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}, .NET {dotnet}";

    /// <summary>When this copy of the app was built (its file's date).</summary>
    public static DateTime Built =>
        File.Exists(Environment.ProcessPath) ? File.GetLastWriteTime(Environment.ProcessPath!) : DateTime.Today;

    /// <summary>
    /// "7.1" from the first line of <c>ffmpeg -version</c> ("ffmpeg version 7.1-essentials_build-www.gyan.dev ..."): a
    /// release number without its build name; a nightly build ("N-118000-g1234") as it is. Null when it is not there.
    /// </summary>
    public static string? FfmpegVersion(string output)
    {
        string first = output.Split('\n', 2)[0].Trim();
        const string Marker = "ffmpeg version ";
        if (!first.StartsWith(Marker, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string rest = first[Marker.Length..];
        int end = rest.IndexOf(' ', StringComparison.Ordinal);
        string version = end > 0 ? rest[..end] : rest;
        int build = version.IndexOf('-', StringComparison.Ordinal);
        return build > 0 && char.IsAsciiDigit(version[0]) ? version[..build] : version;
    }

    /// <summary>The full path of the ffmpeg a PATH leads to, or null when no folder in it has one.</summary>
    public static string? FindFfmpeg(string? path) =>
        (path ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(folder => Path.Combine(folder.Trim('"'), "ffmpeg.exe"))
            .FirstOrDefault(File.Exists);

    /// <summary>
    /// Where ffmpeg is and what to do about it, for Settings. Chocolatey puts a launcher on the PATH that starts the real
    /// ffmpeg as a second program, which adds up over thousands of videos.
    /// </summary>
    public static string FfmpegAdvice(string? ffmpegPath) => ffmpegPath switch
    {
        null => $"ffmpeg is not installed. It is needed for videos (Compress videos, Near duplicates). Suggested: {FfmpegInstaller.Command}",
        _ when IsChocolateyLauncher(ffmpegPath) =>
            $"ffmpeg is in {ffmpegPath}. This is Chocolatey's launcher, which makes reading many videos slower. " +
            $"Suggested, with this app closed: choco uninstall ffmpeg (as administrator), then {FfmpegInstaller.Command}",
        _ => $"ffmpeg is in {ffmpegPath}. Nothing to change.",
    };

    public static bool IsChocolateyLauncher(string ffmpegPath) =>
        Path.GetDirectoryName(ffmpegPath)?.EndsWith(@"\chocolatey\bin", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Runs <c>ffmpeg -version</c> and returns its version, or null when ffmpeg cannot be started.</summary>
    public static string? ReadFfmpegVersion()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("ffmpeg", "-version")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (process is null)
            {
                return null;
            }

            Task<string> output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(5000))
            {
                process.Kill();
                return null;
            }

            return FfmpegVersion(output.Result);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }
}
