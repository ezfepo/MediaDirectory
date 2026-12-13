using System.ComponentModel;
using System.Diagnostics;

namespace PictureDirectory;

/// <summary>Installs ffmpeg with winget, for PCs that do not have it yet.</summary>
internal static class FfmpegInstaller
{
    public const string Command = "winget install --id Gyan.FFmpeg --exact --source winget";

    /// <summary>
    /// Runs winget in its own console window, where the person sees the progress and accepts any terms.
    /// Returns false if ffmpeg is still not usable afterwards. Throws <see cref="Win32Exception"/> without winget.
    /// </summary>
    public static async Task<bool> InstallAsync(CancellationToken token)
    {
        var start = new ProcessStartInfo("winget", Command["winget ".Length..]) { UseShellExecute = true };
        using Process process = Process.Start(start) ?? throw new Win32Exception("winget did not start");
        await process.WaitForExitAsync(token);

        RefreshPath();
        return VideoCompressor.IsToolAvailable();
    }

    /// <summary>Picks up the PATH the installer changed, so the app does not need a restart.</summary>
    public static void RefreshPath()
    {
        IEnumerable<string> folders = new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.Machine, EnvironmentVariableTarget.User }
            .SelectMany(target => (Environment.GetEnvironmentVariable("Path", target) ?? "")
                .Split(';', StringSplitOptions.RemoveEmptyEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        Environment.SetEnvironmentVariable("Path", string.Join(';', folders));
    }
}
