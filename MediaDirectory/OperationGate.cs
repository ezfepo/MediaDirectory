namespace MediaDirectory;

/// <summary>
/// Lets one operation run at a time in the window: a sort or a preview, a near-duplicate search or move, a video scan, a
/// compression or the ffmpeg install. Two at once could move a file another one is reading, hashing or replacing.
/// </summary>
internal sealed class OperationGate
{
    private readonly Lock _lock = new();
    private Turn? _running;

    /// <summary>What is running ("A sort"), or null.</summary>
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

    /// <summary>Why another operation cannot start now (empty when nothing is running).</summary>
    public string BusyMessage
    {
        get
        {
            lock (_lock)
            {
                return _running is { } r
                    ? $"{r.Activity} is running in {r.Page}. Wait for it to finish, or cancel it, before starting something else."
                    : "";
            }
        }
    }

    /// <summary>
    /// Starts an operation, or returns null when another one is running. Disposing the result ends the operation.
    /// </summary>
    public IDisposable? TryStart(string activity, string page)
    {
        lock (_lock)
        {
            if (_running is not null)
            {
                return null;
            }

            _running = new Turn(this, activity, page);
            return _running;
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

    private sealed class Turn(OperationGate gate, string activity, string page) : IDisposable
    {
        public string Activity { get; } = activity;
        public string Page { get; } = page;

        public void Dispose() => gate.End(this);
    }
}
