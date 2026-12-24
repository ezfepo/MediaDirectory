using System.Text;

namespace MediaDirectory;

/// <summary>
/// Lets one operation run at a time: a sort or a preview, a near-duplicate search or move, a video scan, a compression or
/// the ffmpeg install. Two at once could move a file another one is reading, hashing or replacing. It holds across
/// processes too: a second window or a headless run waits its turn, through a lock file that stays open while an
/// operation runs (Windows lets go of it when a process ends, even when it crashes). An idle PC does not go to standby while
/// one runs (<see cref="StayAwake"/>), so a turn must end on the thread that started it.
/// </summary>
/// <param name="lockPath">The lock file shared by every Media Directory process of this user.</param>
/// <param name="knownProblem">Why that lock may not keep others out, known before any operation (see <see cref="DefaultLockProblem"/>).</param>
internal sealed class OperationGate(string lockPath, string? knownProblem = null)
{
    private readonly Lock _lock = new();
    private bool _announced;
    private bool _unusable;
    private Turn? _running;

    /// <summary>The name of the lock file, always: whatever folder is chosen, it can never be one of the person's files.</summary>
    internal const string LockFileName = "operation.lock";

    /// <summary>
    /// The lock file of this user's operations. Tests point it elsewhere, and the smoke test through the
    /// MEDIADIRECTORY_LOCK_DIR variable, so they never wait for (or block) a window that is open.
    /// </summary>
    internal static string DefaultLockPath { get; set; } = LockPathFor(Environment.GetEnvironmentVariable("MEDIADIRECTORY_LOCK_DIR"));

    /// <summary>
    /// Why <see cref="DefaultLockPath"/> may not be the lock other processes use, or null: an account without a local app
    /// data folder locks in the temporary folder, which a window or a run that has that folder does not look at.
    /// </summary>
    internal static string? DefaultLockProblem { get; set; } =
        Environment.GetEnvironmentVariable("MEDIADIRECTORY_LOCK_DIR") is { Length: > 0 } dir && System.IO.Path.IsPathFullyQualified(dir)
            ? null
            : FallbackProblem(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>The warning for a lock in the temporary folder (see <see cref="UsualFolder"/>), or null when there is none.</summary>
    internal static string? FallbackProblem(string localAppData) =>
        System.IO.Path.IsPathFullyQualified(localAppData)
            ? null
            : $"This account has no local app data folder, so the lock file is in the temporary folder ({System.IO.Path.GetTempPath()}): " +
              "another Media Directory window or a scheduled run that uses the usual folder cannot be seen. Operations still run " +
              "one at a time here; do not start them in another window meanwhile.";

    /// <summary>
    /// The lock file in <paramref name="folder"/> when it is a full path (C:\..., \\server\...); otherwise the usual one in
    /// %LocalAppData%\MediaDirectory. A relative folder would differ between a window and a scheduled run.
    /// </summary>
    internal static string LockPathFor(string? folder) =>
        folder is { Length: > 0 } && System.IO.Path.IsPathFullyQualified(folder)
            ? System.IO.Path.Combine(System.IO.Path.GetFullPath(folder), LockFileName)
            : System.IO.Path.Combine(UsualFolder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)), "MediaDirectory", LockFileName);

    /// <summary>
    /// %LocalAppData%, or the temporary folder when an account has none (a task running without its profile): never a
    /// relative path, which would put the lock, and a MediaDirectory folder, wherever the process was started.
    /// </summary>
    internal static string UsualFolder(string localAppData) =>
        System.IO.Path.IsPathFullyQualified(localAppData) ? localAppData : System.IO.Path.GetTempPath();

    /// <summary>
    /// Our text is short: a longer file with the lock's name is someone else's, and it is held without being written over.
    /// </summary>
    private const int MaxLockText = 512;

    /// <summary>
    /// Why other windows and scheduled runs cannot be kept out (the lock file cannot be used), or null. Set the first time.
    /// </summary>
    public string? LockProblem { get; private set; } = knownProblem;

    /// <summary>
    /// Raised once, when <see cref="LockProblem"/> is first set, so the window can say it. It comes from <see cref="TryStart"/>,
    /// after the operation took its turn and before it does anything, so a message shown there cannot stack on the
    /// operation's own dialogs, and nothing else can start meanwhile.
    /// </summary>
    public event EventHandler<string>? LockUnavailable;

    /// <summary>Raised when an operation takes its turn, with the page it runs in (for the taskbar and the side menu).</summary>
    public event EventHandler<string>? Started;

    /// <summary>Raised with how far the running operation is (0 to 1), as its page reports it.</summary>
    public event EventHandler<double>? ProgressChanged;

    /// <summary>Raised when an operation's turn ends: its page, and whether it stopped on an error.</summary>
    public event EventHandler<(string Page, bool Failed)>? Ended;

    /// <summary>Tells how far the running operation is, from 0 to 1 (values outside are pulled in).</summary>
    public void Report(double fraction)
    {
        if (Running is not null && !double.IsNaN(fraction))
        {
            ProgressChanged?.Invoke(this, Math.Clamp(fraction, 0, 1));
        }
    }

    /// <summary>Marks the running operation as stopped by an error; <see cref="Ended"/> says so.</summary>
    public void ReportFailure()
    {
        lock (_lock)
        {
            _running?.Fail();
        }
    }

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
        string? announce;
        Turn turn;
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
            turn = new Turn(this, activity, page, held);
            _running = turn;
            announce = !_announced ? LockProblem : null;
            _announced |= announce is not null;
        }

        if (announce is not null)
        {
            try
            {
                LockUnavailable?.Invoke(this, announce);
            }
            catch
            {
                lock (_lock)
                {
                    _announced = false; // not seen: say it again next time
                }

                turn.Dispose(); // the caller never gets the turn: end it, or this window would refuse everything
                throw;
            }
        }

        turn.Announced = true;
        Started?.Invoke(this, page);
        return turn;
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
            // Unbuffered: a write that fails leaves nothing behind for the close to try (and fail) again.
            held = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, bufferSize: 1);
        }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (!_unusable)
            {
                // Replaces a milder known problem (lock in the temporary folder): now there is no lock at all, so say that.
                _unusable = true;
                _announced = false;
                LockProblem = $"The lock file {lockPath} cannot be used ({ex.Message}), so Media Directory cannot tell whether another " +
                    "window or a scheduled run is working. Operations still run one at a time here; do not start them in another window meanwhile.";
            }

            return true;
        }

        try
        {
            if (held.Length <= MaxLockText)
            {
                held.SetLength(0);
                held.Write(Encoding.UTF8.GetBytes($"{activity} ({page})"));
                held.Flush();
            }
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
            var text = new char[MaxLockText]; // ours is short; a huge file with the lock's name is not read whole
            int read = reader.ReadBlock(text, 0, text.Length);
            return new string(text, 0, read).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private void End(Turn turn)
    {
        bool ended = false;
        lock (_lock)
        {
            if (_running == turn)
            {
                _running = null;
                ended = true;
            }
        }

        if (ended && turn.Announced)
        {
            Ended?.Invoke(this, (turn.Page, turn.Failed)); // only for a turn whose start was told
        }
    }

    private sealed class Turn(OperationGate gate, string activity, string page, FileStream? held) : IDisposable
    {
        private readonly StayAwake _awake = new();
        private bool _ended;

        public string Activity { get; } = activity;
        public string Page { get; } = page;
        public bool Failed { get; private set; }

        public bool Announced { get; set; }

        public void Fail() => Failed = true;

        public void Dispose()
        {
            if (_ended)
            {
                return;
            }

            _ended = true;
            _awake.Dispose();
            Release(held, () => gate.End(this));
        }
    }

    /// <summary>Closes the lock file and ends the turn; the turn ends even when closing the file fails (a lost network share).</summary>
    internal static void Release(IDisposable? held, Action end)
    {
        try
        {
            held?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Windows lets go of the handle all the same; the window must not stay "busy" for good.
        }
        finally
        {
            end();
        }
    }
}
