namespace MediaDirectory;

/// <summary>
/// Makes thumbnails of pictures and videos in the background, a few at a time, and keeps them until <see cref="Clear"/>.
/// <see cref="Get"/> returns a "Loading..." picture at first and raises <see cref="Loaded"/> once the real one is ready,
/// so a long list opens at once and scrolling never waits for a big photo or for ffmpeg.
/// <see cref="Preload"/> goes on with the rest of the list whenever nothing on screen is waiting.
/// Use it from the UI thread only: the work goes to the thread pool and comes back to the UI thread.
/// </summary>
internal sealed class ThumbnailLoader : IDisposable
{
    private readonly Dictionary<string, Image> _thumbnails = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _loading = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _shown = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<(string Path, bool IsVideo)> _wanted = new();
    private readonly Func<string, bool, int, CancellationToken, Task<Image?>> _read;
    private Queue<(string Path, bool IsVideo)> _ahead = new();
    private readonly Func<bool> _holdAhead;
    private TaskCompletionSource? _idle;
    private int _running;
    private bool _paused;
    private readonly HashSet<Image> _placeholders = [];
    private Image _loadingImage;
    private CancellationTokenSource _cancellation = new();

    /// <summary>How many files are read at the same time.</summary>
    internal const int AtOnce = 4;

    /// <summary>Most thumbnails loaded without being shown: each takes up to about 250 KB of memory.</summary>
    internal const int MostAhead = 1000;

    /// <param name="holdAhead">
    /// Whether nothing should be loaded ahead now, because an operation may be moving those files; <see cref="Continue"/>
    /// goes on afterwards. What is on screen is loaded all the same.
    /// </param>
    /// <param name="read">Reads one thumbnail off the UI thread, null when it cannot; tests pass their own.</param>
    public ThumbnailLoader(int size, Func<bool>? holdAhead = null, Func<string, bool, int, CancellationToken, Task<Image?>>? read = null)
    {
        _read = read ?? ReadAsync;
        _holdAhead = holdAhead ?? (() => false);
        Size = size;
        _loadingImage = Placeholder("Loading...");
    }

    /// <summary>Longest side of the thumbnails, in pixels.</summary>
    public int Size { get; }

    /// <summary>Raised on the UI thread when a thumbnail is ready; repaint what shows it.</summary>
    public event EventHandler? Loaded;

    public Image Get(string path, bool isVideo)
    {
        if (_thumbnails.TryGetValue(path, out Image? image))
        {
            return image;
        }

        if (_shown.Add(path) && !_loading.Contains(path))
        {
            _wanted.AddLast((path, isVideo));
            StartNext();
        }

        return _loadingImage;
    }

    /// <summary>Loads these too, in this order, whenever nothing shown is waiting. Replaces what was asked for ahead before.</summary>
    public void Preload(IEnumerable<(string Path, bool IsVideo)> files)
    {
        _ahead = new(files.Where(f => !_thumbnails.ContainsKey(f.Path)).Distinct().Take(MostAhead));
        StartNext();
    }

    /// <summary>
    /// Stops reading files until <see cref="Resume"/>, and waits for the ones being read (a few seconds at most): a file that
    /// is open cannot be moved.
    /// </summary>
    public async Task PauseAsync()
    {
        _paused = true;
        if (_running > 0)
        {
            _idle = new TaskCompletionSource();
            await Task.WhenAny(_idle.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            _idle = null;
        }
    }

    public void Resume()
    {
        _paused = false;
        StartNext();
    }

    /// <summary>Goes on loading ahead, once what held it is over.</summary>
    public void Continue() => StartNext();

    /// <summary>Drops the thumbnails of files that are not in the list any more; the others stay, with no "Loading...".</summary>
    public void KeepOnly(IEnumerable<string> paths)
    {
        var kept = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string path in _thumbnails.Keys.Where(p => !kept.Contains(p)).ToArray())
        {
            _placeholders.Remove(_thumbnails[path]);
            _thumbnails[path].Dispose();
            _thumbnails.Remove(path);
        }
    }

    /// <summary>Draws the "Loading..." and "Cannot show" pictures again in the current colours (after a change of look).</summary>
    public void RefreshPlaceholders()
    {
        _loadingImage.Dispose();
        _loadingImage = Placeholder("Loading...");
        foreach (string path in _thumbnails.Where(t => _placeholders.Contains(t.Value)).Select(t => t.Key).ToArray())
        {
            _thumbnails[path].Dispose();
            _thumbnails.Remove(path); // asked for again, and drawn again, when shown
        }

        _placeholders.Clear();
    }

    /// <summary>Drops every thumbnail and stops the ones still loading, for a new list.</summary>
    public void Clear()
    {
        _cancellation.Cancel();
        _cancellation.Dispose();
        _cancellation = new CancellationTokenSource();
        foreach (Image image in _thumbnails.Values)
        {
            image.Dispose();
        }

        _thumbnails.Clear();
        _placeholders.Clear();
        _loading.Clear();
        _shown.Clear();
        _wanted.Clear();
        _ahead.Clear();
    }

    public void Dispose()
    {
        Clear();
        _cancellation.Cancel();
        _loadingImage.Dispose();
    }

    /// <summary>Starts loads while there is room: first what was shown last, then the ones asked for ahead.</summary>
    private void StartNext()
    {
        while (!_paused && _running < AtOnce)
        {
            if (_wanted.Last is { } last)
            {
                _wanted.RemoveLast();
                Start(last.Value);
            }
            else if (_ahead.Count > 0 && !_holdAhead() && _ahead.TryDequeue(out (string Path, bool IsVideo) next))
            {
                Start(next);
            }
            else
            {
                return;
            }
        }
    }

    private void Start((string Path, bool IsVideo) file)
    {
        if (!_thumbnails.ContainsKey(file.Path) && _loading.Add(file.Path))
        {
            _running++;
            _ = LoadAsync(file.Path, file.IsVideo, _cancellation.Token);
        }
    }

    private async Task LoadAsync(string path, bool isVideo, CancellationToken token)
    {
        try
        {
            Image? read = await _read(path, isVideo, Size, token);
            if (token.IsCancellationRequested)
            {
                read?.Dispose();
                return;
            }

            // Back on the UI thread: the placeholders use the shared fonts, which are not for other threads.
            if (read is null)
            {
                read = Placeholder(isVideo ? "Video" + Environment.NewLine + "double-click to play" : "Cannot show");
                _placeholders.Add(read);
            }

            _loading.Remove(path);
            _thumbnails[path] = read;
            if (_shown.Remove(path))
            {
                Loaded?.Invoke(this, EventArgs.Empty); // one loaded ahead is not on screen: nothing to repaint
            }
        }
        catch (OperationCanceledException)
        {
            // cleared or closed
        }
        finally
        {
            _running--;
            if (_running == 0)
            {
                _idle?.TrySetResult();
            }

            StartNext();
        }
    }

    private static Task<Image?> ReadAsync(string path, bool isVideo, int size, CancellationToken token) =>
        Task.Run<Image?>(async () => isVideo
            ? await VideoSimilarity.ThumbnailAsync(path, size, token)
            : await WicImage.ThumbnailAsync(path, size, token), token);

    private Bitmap Placeholder(string text)
    {
        var bitmap = new Bitmap(Size, Size);
        using Graphics g = Graphics.FromImage(bitmap);
        g.Clear(Theme.ChipBackground);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var brush = new SolidBrush(Theme.Muted);
        g.DrawString(text, Theme.Small, brush, new RectangleF(0, 0, Size, Size), format);
        return bitmap;
    }
}
