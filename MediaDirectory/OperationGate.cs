using System.Text;

namespace MediaDirectory;

/// <summary>
/// Lets one operation run at a time: a sort or a preview, a near-duplicate search or move, a video scan, a compression or
/// the ffmpeg install. Two at once could move a file another one is reading, hashing or replacing. It holds across
/// processes too: a second window or a headless run waits its turn, through a lock file that stays open while an
/// operation runs (Windows lets go of it when a process ends, even when it crashes).
/// </summary>
internal sealed class OperationGate(string lockPath)
{
    private readonly Lock _lock = new();
    private Turn? _running;

    /// <summary>
    /// The lock file of this user's operations. Tests point it elsewhere, and the smoke test through the
    /// MEDIADIRECTORY_LOCK variable, so they never wait for (or block) a window that is open.
    /// </summary>
    internal static string DefaultLockPath { get; set; } =
        Environment.GetEnvironmentVariable("MEDIADIRECTORY_LOCK") is { Length: > 0 } path
            ? path
            : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MediaDirectory", "operation.lock");

    /// <summary>What is running in this window ("A sort"), or null.</summary>
    public string? Running
    {
        get
        {
            lock (_lock)
            {
                return _running?.Activity;
            }
        }
    }

    /// <summary>Why the last <see cref="TryStart"/> was refused.</summary>
    public string BusyMessage { get; private set; } = "";

    /// <summary>
    /// Starts an operation, or returns null when another one is running here or in another Media Directory process
    /// (then <see cref="BusyMessage"/> says which). Disposing the result ends the operation.
    /// </summary>
    public IDisposable? TryStart(string activity, string page)
    {
        lock (_lock)
        {
            if (_running is not null)
            {
                BusyMessage = $"{_running.Activity} is running in {_running.Page}. Wait for it to finish, or cancel it, before starting something else.";
                return null;
            }

            if (!TryHold(activity, page, out FileStream? held))
            {
                string other = ReadOther() is { Length: > 0 } text ? text : "Another operation";
                BusyMessage = $"{other} is running in another Media Directory window or a scheduled run. Wait for it to finish before starting something else.";
                return null;
            }

            BusyMessage = "";
            _running = new Turn(this, activity, page, held);
            return _running;
        }
    }

    /// <summary>
    /// Opens the lock file for this process alone (others may only read it) and writes what runs. False only when another
    /// process holds it. When the file cannot be used at all (no access, full disk), the operation still runs, guarded
    /// in this window only: refusing every operation for good would be worse.
    /// </summary>
    private bool TryHold(string activity, string page, out FileStream? held)
    {
        held = null;
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(lockPath)!);
            held = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }

        try
        {
            held.SetLength(0);
            held.Write(Encoding.UTF8.GetBytes($"{activity} ({page})"));
            held.Flush();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Held all the same; only the text another process would show is missing.
        }

        return true;
    }

    private static bool IsSharingViolation(IOException ex) => (ex.HResult & 0xFFFF) is 32 or 33; // sharing or lock violation

    private string ReadOther()
    {
        try
        {
            using var stream = new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd().Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private void End(Turn turn)
    {
        lock (_lock)
        {
            if (_running == turn)
            {
                _running = null;
            }
        }
    }

    private sealed class Turn(OperationGate gate, string activity, string page, FileStream? held) : IDisposable
    {
        private bool _ended;

        public string Activity { get; } = activity;
        public string Page { get; } = page;

        public void Dispose()
        {
            if (_ended)
            {
                return;
            }

            _ended = true;
            held?.Dispose();
            gate.End(this);
        }
    }
}
