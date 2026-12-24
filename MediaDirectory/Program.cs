namespace MediaDirectory;

internal static class Program
{
    /// <summary>
    /// The main entry point for the application. With no arguments it shows the window; with
    /// arguments it runs headless (see <see cref="RunHeadless"/>).
    /// </summary>
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            return RunHeadless(args);
        }

        ApplicationConfiguration.Initialize();
        // The window only opens on the person's own settings: without their library a sort would miss its duplicates.
        AppSettings? settings = AppSettings.LoadOrGiveUp(
            () => AppSettings.Load(AppSettings.DefaultPath, AppSettings.LegacyLibraryPath,
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
            problem => MessageBox.Show(
                $"{problem}{Environment.NewLine}{Environment.NewLine}Media Directory does not open without your settings, " +
                "so that nothing is sorted or saved without your library.",
                "Media Directory", MessageBoxButtons.RetryCancel, MessageBoxIcon.Warning) == DialogResult.Retry);
        if (settings is null)
        {
            return 0;
        }

        Theme.Start(settings.Appearance); // before the window, so it opens in the right look
        Application.Run(new frmMain(settings));
        return 0;
    }

    /// <summary>
    /// <c>MediaDirectory.exe --dir &lt;folder&gt; [--library &lt;folder&gt;] [--no-duplicates] [--no-review]
    /// [--no-classifier] [--group-by-month]</c>. Progress and the final summary go to
    /// <c>&lt;folder&gt;\_mediadirectory-progress.txt</c>. Exit codes: 0 done, 1 error or stopped early, 2 bad arguments,
    /// 3 another operation was running (nothing done).
    /// </summary>
    private static int RunHeadless(string[] args)
    {
        string? directory = ValueOf(args, "--dir");
        if (directory is null || !Directory.Exists(directory))
        {
            return 2;
        }

        // One operation at a time, also across the window and other headless runs.
        bool similar = args.Contains("--similar");
        var gate = new OperationGate(OperationGate.DefaultLockPath, OperationGate.DefaultLockProblem);
        using IDisposable? turn = gate.TryStart(similar ? "A headless near-duplicate search" : "A headless sort", "a scheduled run");
        if (turn is null)
        {
            // Added, not written over: the progress file may be the one of the run that is going on.
            WriteProgress(Path.Combine(directory, "_mediadirectory-progress.txt"),
                $"{Environment.NewLine}{DateTime.Now:yyyy-MM-dd HH:mm:ss} BUSY: {gate.BusyMessage} Nothing was done.{Environment.NewLine}", append: true);
            return 3;
        }

        string lockNote = gate.LockProblem is null ? "" : $"Warning: {gate.LockProblem}";
        if (similar)
        {
            return RunSimilar(directory, args.Contains("--move-similar"), args.Contains("--similar-videos"), lockNote);
        }

        var options = new OrganizeOptions(
            directory,
            ValueOf(args, "--library"),
            DetectDuplicates: !args.Contains("--no-duplicates"),
            FlagSuspicious: !args.Contains("--no-review"),
            UseClassifier: !args.Contains("--no-classifier"),
            GroupByMonth: args.Contains("--group-by-month"));

        string progressPath = Path.Combine(directory, "_mediadirectory-progress.txt");
        var progress = new FileProgress(progressPath);
        try
        {
            OrganizeSummary s = MediaOrganizer.RunAsync(options, progress).GetAwaiter().GetResult();
            WriteProgress(progressPath, string.Join(Environment.NewLine,
                $"Finished {DateTime.Now:yyyy-MM-dd HH:mm:ss}",
                $"Library files indexed: {s.LibraryFiles}",
                $"Duplicates: {s.Duplicates}",
                $"Memes, flyers and screenshots: {s.Classified}",
                $"Doubtful: {s.Review}",
                $"Moved to date folders: {s.Dated}",
                $"Left in place: {s.LeftInPlace}",
                $"Errors: {s.Failed}",
                s.ClassifierUnavailable ? "Classifier not available" : "",
                s.VideosNotChecked ? "WhatsApp videos not checked for ads and text: ffmpeg was not found" : "",
                s.CacheNotSaved is null ? "" : $"Hash cache not saved: {s.CacheNotSaved}",
                s.LogFailed is null ? "" : $"Stopped: {s.LogFailed}",
                lockNote));
            return ExitCode(s);
        }
        catch (Exception ex)
        {
            WriteProgress(progressPath, $"{Environment.NewLine}ERROR: {ex}{Environment.NewLine}{lockNote}", append: true);
            return 1;
        }
    }

    /// <summary>
    /// <c>MediaDirectory.exe --dir &lt;folder&gt; --similar [--move-similar] [--similar-videos]</c>: looks for lesser copies of the
    /// pictures under the folder; only moves them to <c>_similar</c> with <c>--move-similar</c> (otherwise a report is written).
    /// </summary>
    private static int RunSimilar(string directory, bool move, bool videos, string lockNote)
    {
        string progressPath = Path.Combine(directory, "_mediadirectory-progress.txt");
        try
        {
            SimilarSummary s = SimilarFinder.Run(new SimilarOptions(directory, move), new FileProgress(progressPath));
            if (!move && s.Matches.Count > 0)
            {
                SimilarFinder.WriteReport(directory, s.Matches);
            }

            VideoSimilarSummary? v = null;
            if (videos && NearDuplicateSearch.VideoToolAvailable())
            {
                v = VideoSimilarity.RunAsync(new VideoSimilarOptions(directory, move), new FileProgress(progressPath)).GetAwaiter().GetResult();
                if (!move && v.Matches.Count > 0)
                {
                    VideoSimilarity.WriteReport(directory, v.Matches);
                }
            }

            List<string> lines =
            [
                $"Finished {DateTime.Now:yyyy-MM-dd HH:mm:ss}",
                $"Pictures read: {s.ImagesScanned}",
                $"Unreadable: {s.Unreadable}",
                $"Lesser copies found: {s.Matches.Count}",
                $"Moved: {s.Moved}",
                $"Errors: {s.Failed}",
            ];
            if (v is not null)
            {
                lines.Add($"Videos read: {v.VideosScanned}; unreadable: {v.Unreadable}; lesser copies: {v.Matches.Count}; moved: {v.Moved}; errors: {v.Failed}");
            }
            else if (videos)
            {
                lines.Add("Videos skipped: ffmpeg was not found.");
            }

            lines.Add(lockNote);
            WriteProgress(progressPath, string.Join(Environment.NewLine, lines));
            return 0;
        }
        catch (Exception ex)
        {
            WriteProgress(progressPath, $"{Environment.NewLine}ERROR: {ex}{Environment.NewLine}{lockNote}", append: true);
            return 1;
        }
    }

    /// <summary>
    /// Writes (or adds to) the progress file, trying for about 3 seconds while another run is writing it. The progress file
    /// is only a report: when it still cannot be written, the run's result and exit code stand.
    /// </summary>
    internal static void WriteProgress(string path, string text, bool append = false)
    {
        for (int attempt = 1; attempt <= 30; attempt++)
        {
            try
            {
                if (append)
                {
                    File.AppendAllText(path, text);
                }
                else
                {
                    File.WriteAllText(path, text);
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }

    /// <summary>0 when the sort ran through; 1 when it stopped early, so a scheduled task does not report success.</summary>
    internal static int ExitCode(OrganizeSummary s) => s.LogFailed is null ? 0 : 1;

    private static string? ValueOf(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>Writes the latest progress line to a file, every 50 reports (plus the first ones).</summary>
    private sealed class FileProgress(string path) : IProgress<string>
    {
        private int _count;

        public void Report(string value)
        {
            if (_count++ % 50 != 0)
            {
                return;
            }

            try
            {
                File.WriteAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {value}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Progress is best-effort.
            }
        }
    }
}
