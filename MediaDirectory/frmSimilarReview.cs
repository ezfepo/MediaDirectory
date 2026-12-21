using System.Diagnostics;

namespace MediaDirectory;

/// <summary>
/// Shows each lesser copy next to the file it would be kept for, so the user can untick the wrong ones
/// before anything is moved. Double-click a picture to open the file.
/// </summary>
internal sealed class frmSimilarReview : Form
{
    private const int ThumbSize = 180;
    private const string MoveColumn = "Move";
    private const string KeptColumn = "Kept";
    private const string CopyColumn = "Copy";
    private const string DetailsColumn = "Details";

    private readonly string _root;
    private readonly List<SimilarCandidate> _candidates;
    private readonly Dictionary<string, Image> _thumbnails = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _loading = new(StringComparer.OrdinalIgnoreCase);

    // Thumbnails are made in the background, two at a time, so scrolling never waits for a big photo or for ffmpeg.
    private readonly SemaphoreSlim _loaders = new(2);
    private readonly CancellationTokenSource _closing = new();
    private readonly Image _loadingImage = Placeholder("Loading...");
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        BackgroundColor = SystemColors.Window,
        AutoGenerateColumns = false,
    };
    private readonly Button _btnCheckAll = new() { Text = "Check all", AutoSize = true };
    private readonly Button _btnUncheckAll = new() { Text = "Uncheck all", AutoSize = true };
    private readonly Button _btnMove = new() { Text = $"Move checked copies to {SimilarFinder.SimilarFolder}", AutoSize = true };
    private readonly Button _btnClose = new() { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
    private readonly Label _lblStatus = new() { AutoSize = true, Padding = new Padding(6, 8, 0, 0) };

    public frmSimilarReview(string root, IEnumerable<SimilarCandidate> candidates)
    {
        _root = root;
        _candidates = [.. candidates];

        Text = $"Review near duplicates ({_candidates.Count})";
        ClientSize = new Size(1000, 700);
        StartPosition = FormStartPosition.CenterParent;
        CancelButton = _btnClose;

        _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = MoveColumn, HeaderText = "Move", Width = 50 });
        _grid.Columns.Add(new DataGridViewImageColumn
        {
            Name = KeptColumn,
            HeaderText = "Kept",
            Width = ThumbSize + 10,
            ImageLayout = DataGridViewImageCellLayout.Zoom,
            ReadOnly = true,
        });
        _grid.Columns.Add(new DataGridViewImageColumn
        {
            Name = CopyColumn,
            HeaderText = "Copy (would be moved)",
            Width = ThumbSize + 10,
            ImageLayout = DataGridViewImageCellLayout.Zoom,
            ReadOnly = true,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = DetailsColumn,
            HeaderText = "Details",
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            ReadOnly = true,
            DefaultCellStyle = new DataGridViewCellStyle { WrapMode = DataGridViewTriState.True, Alignment = DataGridViewContentAlignment.TopLeft },
        });
        _grid.RowTemplate.Height = ThumbSize + 10;

        foreach (SimilarCandidate c in _candidates)
        {
            // The thumbnails are filled in by OnCellFormatting when the row is shown.
            DataGridViewRow row = _grid.Rows[_grid.Rows.Add()];
            row.Cells[MoveColumn].Value = true;
            row.Cells[DetailsColumn].Value = Describe(c);
            row.Tag = c;
        }

        _grid.CellFormatting += OnCellFormatting;
        _grid.CellDoubleClick += OnCellDoubleClick;
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty)
            {
                _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            }
        };
        _grid.CellValueChanged += (_, _) => UpdateStatus();

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(6) };
        buttons.Controls.AddRange([_btnCheckAll, _btnUncheckAll, _btnMove, _btnClose, _lblStatus]);
        Controls.Add(_grid);
        Controls.Add(buttons);

        _btnCheckAll.Click += (_, _) => SetAll(true);
        _btnUncheckAll.Click += (_, _) => SetAll(false);
        _btnMove.Click += async (_, _) => await MoveCheckedAsync();
        FormClosing += (_, e) => e.Cancel |= _moving; // never close halfway through a move
        FormClosed += (_, _) =>
        {
            _closing.Cancel();
            foreach (Image image in _thumbnails.Values)
            {
                image.Dispose();
            }

            _thumbnails.Clear();
            _loadingImage.Dispose();
        };

        UpdateStatus();
    }

    private static string Describe(SimilarCandidate c) => string.Join(Environment.NewLine,
        $"Kept: {c.KeeperPath}",
        $"      {c.KeeperWidth}x{c.KeeperHeight}, {Megabytes(c.KeeperSize)}",
        $"Copy: {c.CopyPath}",
        $"      {c.CopyWidth}x{c.CopyHeight}, {Megabytes(c.CopySize)}",
        $"Difference: {c.Distance} of 64 bits" + (c.IsVideo ? " (worst of 3 frames)" : ""),
        "Double-click a picture to open it.");

    private static string Megabytes(long bytes) => $"{bytes / 1_048_576.0:0.0} MB";

    private void OnCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || _grid.Rows[e.RowIndex].Tag is not SimilarCandidate c)
        {
            return;
        }

        string? column = _grid.Columns[e.ColumnIndex].Name;
        if (column is KeptColumn or CopyColumn)
        {
            // Loaded only when the row is shown, so a long list opens at once.
            e.Value = Thumbnail(column == KeptColumn ? c.KeeperPath : c.CopyPath, c.IsVideo);
            e.FormattingApplied = true;
        }
    }

    private Image Thumbnail(string path, bool isVideo)
    {
        if (_thumbnails.TryGetValue(path, out Image? image))
        {
            return image;
        }

        if (_loading.Add(path))
        {
            _ = LoadThumbnailAsync(path, isVideo);
        }

        return _loadingImage;
    }

    /// <summary>Started on the UI thread, so it comes back to it to store the thumbnail and repaint.</summary>
    private async Task LoadThumbnailAsync(string path, bool isVideo)
    {
        Image image;
        try
        {
            await _loaders.WaitAsync(_closing.Token);
            try
            {
                CancellationToken token = _closing.Token;
                image = await Task.Run(async () => isVideo
                    ? await VideoSimilarity.ThumbnailAsync(path, ThumbSize, token) ?? Placeholder("Video" + Environment.NewLine + "double-click to play")
                    : await WicImage.ThumbnailAsync(path, ThumbSize, token) ?? Placeholder("Cannot show"), token);
            }
            finally
            {
                _loaders.Release();
            }
        }
        catch (OperationCanceledException)
        {
            return; // the window was closed
        }

        if (IsDisposed || _closing.IsCancellationRequested)
        {
            image.Dispose();
            return;
        }

        _thumbnails[path] = image;
        _grid.Invalidate();
    }

    private static Bitmap Placeholder(string text)
    {
        var bitmap = new Bitmap(ThumbSize, ThumbSize);
        using Graphics g = Graphics.FromImage(bitmap);
        g.Clear(Color.Gainsboro);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, SystemFonts.DefaultFont, Brushes.DimGray, new RectangleF(0, 0, ThumbSize, ThumbSize), format);
        return bitmap;
    }

    private void OnCellDoubleClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || _grid.Rows[e.RowIndex].Tag is not SimilarCandidate c)
        {
            return;
        }

        string? column = _grid.Columns[e.ColumnIndex].Name;
        string? path = column == KeptColumn ? c.KeeperPath : column == CopyColumn ? c.CopyPath : null;
        if (path is not null && File.Exists(path))
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
    }

    private void SetAll(bool value)
    {
        foreach (DataGridViewRow row in _grid.Rows)
        {
            row.Cells[MoveColumn].Value = value;
        }

        UpdateStatus();
    }

    private List<DataGridViewRow> CheckedRows() =>
        [.. _grid.Rows.Cast<DataGridViewRow>().Where(r => r.Cells[MoveColumn].Value is true)];

    private void UpdateStatus() => _lblStatus.Text = $"{CheckedRows().Count} of {_grid.Rows.Count} checked";

    private async Task MoveCheckedAsync()
    {
        List<DataGridViewRow> rows = CheckedRows();
        if (rows.Count == 0)
        {
            return;
        }

        if (MessageBox.Show(this, $"Move {rows.Count} files to {SimilarFinder.SimilarFolder}? Nothing is deleted.", Text,
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
        {
            return;
        }

        List<SimilarCandidate> candidates = [.. rows.Select(r => (SimilarCandidate)r.Tag!)];
        List<SimilarCandidate> movedFiles = []; // filled by the background move, read only after it finished
        var progress = new Progress<string>(message => _lblStatus.Text = message);
        SetMoving(true);
        try
        {
            // Off the UI thread, so the window keeps painting while hundreds of files move.
            (int moved, int failed) = await Task.Run(() =>
                SimilarFinder.MoveCopies(_root, candidates, progress, movedFiles: movedFiles));

            MessageBox.Show(this, $"Moved: {moved}." +
                (failed > 0 ? $" Not moved (missing, kept file gone, locked or in a reviewed folder): {failed}." : "") +
                $" Details in {SimilarFinder.LogFileName}.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (IOException ex)
        {
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            var moved = movedFiles.ToHashSet();
            foreach (DataGridViewRow row in rows.Where(r => moved.Contains((SimilarCandidate)r.Tag!)))
            {
                _grid.Rows.Remove(row);
            }

            SetMoving(false);
            UpdateStatus();
        }
    }

    private bool _moving;

    private void SetMoving(bool moving)
    {
        _moving = moving;
        Cursor = moving ? Cursors.WaitCursor : Cursors.Default;
        _grid.Enabled = _btnCheckAll.Enabled = _btnUncheckAll.Enabled = _btnMove.Enabled = _btnClose.Enabled = !moving;
    }
}
