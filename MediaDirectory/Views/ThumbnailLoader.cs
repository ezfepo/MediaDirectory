namespace MediaDirectory;

/// <summary>
/// Makes thumbnails of pictures and videos in the background, two at a time, and keeps them until <see cref="Clear"/>.
/// <see cref="Get"/> returns a "Loading..." picture at first and raises <see cref="Loaded"/> once the real one is ready,
/// so a long list opens at once and scrolling never waits for a big photo or for ffmpeg.
/// Use it from the UI thread only: the work goes to the thread pool and comes back to the UI thread.
/// </summary>
internal sealed class ThumbnailLoader : IDisposable
{
    private readonly Dictionary<string, Image> _thumbnails = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _loading = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _loaders = new(2);
    private readonly HashSet<Image> _placeholders = [];
    private Image _loadingImage;
    private CancellationTokenSource _cancellation = new();

    public ThumbnailLoader(int size)
    {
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

        if (_loading.Add(path))
        {
            _ = LoadAsync(path, isVideo, _cancellation.Token);
        }

        return _loadingImage;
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
    }

    public void Dispose()
    {
        Clear();
        _cancellation.Cancel();
        _loadingImage.Dispose();
    }

    private async Task LoadAsync(string path, bool isVideo, CancellationToken token)
    {
        Image? read;
        try
        {
            await _loaders.WaitAsync(token);
            try
            {
                int size = Size;
                read = await Task.Run(async () => isVideo
                    ? await VideoSimilarity.ThumbnailAsync(path, size, token)
                    : await WicImage.ThumbnailAsync(path, size, token), token);
            }
            finally
            {
                _loaders.Release();
            }
        }
        catch (OperationCanceledException)
        {
            return; // cleared or closed
        }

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
        Loaded?.Invoke(this, EventArgs.Empty);
    }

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
