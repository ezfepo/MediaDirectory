using System.Drawing;

namespace MediaDirectory.Tests;

public sealed class ThumbnailLoaderTests : IDisposable
{
    private readonly List<string> _started = [];
    private readonly Dictionary<string, TaskCompletionSource<Image?>> _reads = [];
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private readonly ThumbnailLoader _loader;
    private bool _hold;

    public ThumbnailLoaderTests()
    {
        SynchronizationContext.SetSynchronizationContext(null); // what follows a read runs at once, on this thread
        _loader = new ThumbnailLoader(20, () => _hold, (path, _, _, _) =>
        {
            _started.Add(path);
            return (_reads[path] = new TaskCompletionSource<Image?>()).Task;
        });
    }

    public void Dispose()
    {
        _loader.Dispose();
        SynchronizationContext.SetSynchronizationContext(_context);
    }

    [Fact]
    public void What_is_shown_goes_before_what_was_asked_for_ahead()
    {
        _loader.Preload(Files("a", "b", "c", "d", "e", "f"));
        Assert.Equal(["a", "b", "c", "d"], _started);

        _loader.Get("x", false);
        _loader.Get("y", false);
        _loader.Get("y", false); // painted again
        Finish("a");
        Finish("b");
        Finish("c");

        Assert.Equal(["a", "b", "c", "d", "y", "x", "e"], _started);
    }

    [Fact]
    public void Each_file_is_read_once_and_only_the_shown_ones_repaint()
    {
        int repaints = 0;
        _loader.Loaded += (_, _) => repaints++;
        _loader.Preload(Files("a", "b", "a"));
        Image waiting = _loader.Get("a", false);

        Finish("b");
        Assert.Equal(0, repaints);
        Finish("a");

        Assert.Equal(1, repaints);
        Assert.NotSame(waiting, _loader.Get("a", false));
        Assert.Equal(["a", "b"], _started);
    }

    [Fact]
    public async Task A_pause_waits_for_the_files_being_read_and_starts_no_other()
    {
        _loader.Preload(Files("a", "b", "c", "d", "e"));
        Task pause = _loader.PauseAsync();
        _loader.Get("x", false);
        Finish("a");
        Finish("b");
        Finish("c");
        Assert.False(pause.IsCompleted);
        Finish("d");
        await pause;
        Assert.Equal(["a", "b", "c", "d"], _started);

        _loader.Resume();
        Assert.Equal(["a", "b", "c", "d", "x", "e"], _started);
    }

    [Fact]
    public void A_new_list_forgets_the_old_one()
    {
        _loader.Preload(Files("a", "b", "c", "d", "e"));
        _loader.Clear();
        Finish("a");
        Assert.Equal(4, _started.Count);

        _loader.Get("a", false);
        Assert.Equal("a", _started[^1]);
    }

    [Fact]
    public void Nothing_is_loaded_ahead_while_an_operation_runs()
    {
        _hold = true;
        _loader.Preload(Files("a", "b"));
        _loader.Get("x", false);
        Assert.Equal(["x"], _started);

        _hold = false;
        _loader.Continue();
        Assert.Equal(["x", "a", "b"], _started);
    }

    [Fact]
    public void Files_still_in_the_list_keep_their_picture()
    {
        _loader.Preload(Files("a", "b"));
        Finish("a");
        Finish("b");
        Image a = _loader.Get("a", false);

        _loader.KeepOnly(["a"]);

        Assert.Same(a, _loader.Get("a", false));
        _loader.Get("b", false);
        Assert.Equal(["a", "b", "b"], _started);
    }

    private static IEnumerable<(string, bool)> Files(params string[] names) => names.Select(n => (n, false));

    private void Finish(string path) => _reads[path].SetResult(new Bitmap(2, 2));
}
