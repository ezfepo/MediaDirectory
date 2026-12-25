namespace MediaDirectory;

/// <summary>
/// The "Review folders" section: every file the app set aside (_review, _memes_and_flyers, _duplicates, _similar) under a
/// folder, with why and where "Back to day folder" would put it. Checked files go back, stay where they are as reviewed,
/// or go to the Recycle Bin, where there is one. Nothing is deleted for good.
/// </summary>
internal sealed class ReviewView : UserControl, IShortcutPage
{
    private const string Product = "Media Directory";
    private const int ThumbLogical = 88;
    private const string CheckColumn = "Check";
    private const string ThumbColumn = "Thumb";
    private const string KeptColumn = "Kept";
    private bool _checkingAll;

    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly OperationGate _gate;
    private readonly Label _intro;
    private readonly ComboBox _folder = new()
    {
        Dock = DockStyle.Fill,
        Font = Theme.Body,
        AutoCompleteMode = AutoCompleteMode.SuggestAppend,
        AutoCompleteSource = AutoCompleteSource.FileSystemDirectories,
        Anchor = AnchorStyles.Left | AnchorStyles.Right,
        Margin = new Padding(0, 2, 8, 0),
    };
    private readonly Button _browse = Theme.SecondaryButton("Browse...");
    private readonly Button _look = Theme.SecondaryButton("Look again");
    private readonly FlowLayoutPanel _filters = new() { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 4, 0, 4) };
    private readonly Dictionary<string, LinkLabel> _filterLinks = [];
    private readonly LinkLabel _checkAll = Link("Check all");
    private readonly LinkLabel _uncheckAll = Link("Uncheck all");
    private readonly LinkLabel _goSort = new() { Text = "Go to Sort new files", AutoSize = true, Visible = false, Margin = new Padding(2, 4, 0, 0) };

    /// <summary>Raised to open another section ("sort"), from the empty page's link.</summary>
    public event EventHandler<string>? GoTo;

    private readonly Label _note = new() { AutoSize = true, Dock = DockStyle.Fill, Font = Theme.Small, ForeColor = Theme.Muted, Margin = new Padding(2, 4, 0, 0) };
    private readonly Card _listCard = new() { AutoSize = false, Dock = DockStyle.Fill, Padding = new Padding(4) };
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoGenerateColumns = false,
        BorderStyle = BorderStyle.None,
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
        AccessibleName = "Files set aside",
        Margin = Padding.Empty,
    };
    private readonly Label _status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Muted, Font = Theme.Small };
    private readonly Button _explorer = Theme.SecondaryButton("Open in Explorer");
    private readonly Button _recycle = Theme.SecondaryButton("Move to Recycle Bin");
    private readonly Button _keep = Theme.SecondaryButton("Keep here");
    private readonly Button _back = Theme.SecondaryButton("Back to day folder");
    private readonly FolderBrowserDialog _dialog = new();
    private readonly ThinProgressBar _bar = new() { AccessibleName = "Progress", Visible = false };

    private List<ReviewRow> _rows = [];
    private string? _filter; // a folder name, "Reviewed", or null for all not reviewed
    private string _root = "";
    private bool _busy;
    private bool _loaded;
    private string _result = ""; // what the last action did, shown until the next look
    private ThumbnailLoader? _thumbnails;

    public ReviewView(AppSettings settings, Action save, OperationGate gate)
    {
        _settings = settings;
        _save = save;
        _gate = gate;
        Dock = DockStyle.Fill;
        BackColor = Theme.Content;
        Font = Theme.Body;

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(36, 28, 36, 20) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(Theme.TitleLabel("Review folders"));
        _intro = Theme.MutedLabel("Files the app set aside. Nothing here is deleted unless you choose the Recycle Bin, and nothing is ever overwritten.");
        _intro.Margin = new Padding(0, 0, 0, 14);
        root.Controls.Add(_intro);

        var folderCard = new Card { Padding = new Padding(18, 12, 18, 12) };
        folderCard.AddRow(new Label { Text = "Folder", Font = Theme.Strong, AutoSize = true, Margin = new Padding(0, 0, 0, 6) });
        var folderRow = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, Margin = Padding.Empty };
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _look.Margin = new Padding(8, 0, 0, 0);
        folderRow.Controls.Add(_folder, 0, 0);
        folderRow.Controls.Add(_browse, 1, 0);
        folderRow.Controls.Add(_look, 2, 0);
        folderCard.AddRow(folderRow);
        folderCard.AddRow(Theme.MutedLabel("Its subfolders are looked at too. Usually the library.", Theme.Small));
        root.Controls.Add(folderCard);

        root.Controls.Add(_filters);

        _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = CheckColumn, HeaderText = "", Width = 36, Resizable = DataGridViewTriState.False });
        _grid.Columns.Add(new DataGridViewImageColumn { Name = ThumbColumn, HeaderText = "This file", ImageLayout = DataGridViewImageCellLayout.Zoom, ReadOnly = true, Resizable = DataGridViewTriState.False });
        // The file it is a copy of (_similar, _duplicates), when it is still there, to decide without opening either.
        _grid.Columns.Add(new DataGridViewImageColumn
        {
            Name = KeptColumn,
            HeaderText = "Copy of",
            ImageLayout = DataGridViewImageCellLayout.Zoom,
            ReadOnly = true,
            Resizable = DataGridViewTriState.False,
            DefaultCellStyle = new DataGridViewCellStyle { NullValue = null }, // empty, not the "missing image" cross
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "File", HeaderText = "File", ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 32 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Folder", HeaderText = "Folder", ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Why", HeaderText = "Why", ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 30 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Back", HeaderText = "Back goes to", ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 38 });
        _grid.ColumnHeadersDefaultCellStyle.Font = Theme.Strong;
        _grid.Columns["File"]!.DefaultCellStyle.Font = Theme.Mono;
        _grid.Columns["Back"]!.DefaultCellStyle.Font = Theme.Mono;
        Theme.StyleGrid(_grid);
        _grid.CellFormatting += OnCellFormatting;
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty)
            {
                _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            }
        };
        _grid.CellValueChanged += (_, _) =>
        {
            if (!_checkingAll)
            {
                UpdateChecked();
            }
        };
        FileMenu.Attach(_grid, (row, column) => _grid.Rows[row].Tag is not ReviewRow r ? null
            : column >= 0 && _grid.Columns[column].Name == KeptColumn ? r.Kept // the original's own menu
            : r.Item.Path);

        var gridHeader = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(8, 4, 0, 4) };
        gridHeader.Controls.AddRange([_checkAll, _uncheckAll]);
        var gridArea = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Margin = Padding.Empty };
        gridArea.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        gridArea.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        gridArea.Controls.Add(gridHeader, 0, 0);
        gridArea.Controls.Add(_grid, 0, 1);
        _listCard.AddRow(gridArea);
        _listCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(_listCard);
        root.Controls.Add(_note);
        root.Controls.Add(_goSort);
        _goSort.LinkClicked += (_, _) => GoTo?.Invoke(this, "sort");

        root.Controls.Add(_bar);
        root.Controls.Add(Theme.Line(Theme.Border));
        Button[] buttons = [_explorer, _recycle, _keep, _back];
        var footer = new TableLayoutPanel { ColumnCount = buttons.Length + 1, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 0) };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.Controls.Add(_status, 0, 0);
        for (int i = 0; i < buttons.Length; i++)
        {
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            buttons[i].Anchor = AnchorStyles.Right;
            buttons[i].Margin = new Padding(8, 3, 0, 3);
            footer.Controls.Add(buttons[i], i + 1, 0);
        }

        root.Controls.Add(footer);
        for (int i = 0; i < root.Controls.Count; i++)
        {
            root.RowStyles.Add(root.Controls[i] == _listCard ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
        }

        Controls.Add(root);

        _browse.Click += async (_, _) => await BrowseAsync();
        _look.Click += async (_, _) => await LookAsync();
        _folder.SelectedIndexChanged += async (_, _) => await LookAsync();
        _checkAll.LinkClicked += (_, _) => SetShownChecked(true);
        _uncheckAll.LinkClicked += (_, _) => SetShownChecked(false);
        _explorer.Click += (_, _) => OpenInExplorer();
        _recycle.Click += async (_, _) => await ActAsync(ReviewAction.Recycle);
        _keep.Click += async (_, _) => await ActAsync(ReviewAction.Keep);
        _back.Click += async (_, _) => await ActAsync(ReviewAction.Back);
        VisibleChanged += async (_, _) =>
        {
            if (Visible)
            {
                RefreshFolders();
                UpdateAcceptButton();
                if (!_loaded)
                {
                    await LookAsync();
                }
            }
        };
        Theme.Changed += OnThemeChanged;
        Disposed += (_, _) =>
        {
            Theme.Changed -= OnThemeChanged;
            _thumbnails?.Dispose();
        };

        _folder.Text = settings.ReviewFolder.Length > 0 ? settings.ReviewFolder : settings.LibraryPath;
        ShowRows();
    }

    private enum ReviewAction { Back, Keep, Recycle }

    /// <summary>True while files are being moved; the main window does not close then.</summary>
    public bool IsBusy => _busy;

    public void FocusFind() => _folder.Focus();

    public bool ReadAgain()
    {
        _ = LookAsync();
        return true;
    }

    public bool CancelRunning() => false;

    /// <summary>The button Enter presses: only "Look again", which reads; moving needs a click.</summary>
    public Button? RunButton => _busy ? null : _look;

    /// <summary>The folders offered: the library, the last one looked at, the recent ones.</summary>
    public void RefreshFolders()
    {
        string text = _folder.Text;
        _folder.Items.Clear();
        _folder.Items.AddRange([.. new[] { _settings.LibraryPath, _settings.ReviewFolder }
            .Concat(_settings.RecentFolders)
            .Where(f => f.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)]);
        _folder.Text = text;
    }

    private static LinkLabel Link(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(0, 2, 16, 2) };

    private async Task BrowseAsync()
    {
        if (Directory.Exists(_folder.Text.Trim()))
        {
            _dialog.InitialDirectory = _folder.Text.Trim();
        }

        if (_dialog.ShowDialog(FindForm()) == DialogResult.OK)
        {
            _folder.Text = _dialog.SelectedPath;
            await LookAsync();
        }
    }

    /// <summary>Lists the files set aside under the folder in the box (reads only).</summary>
    private async Task LookAsync(bool keepResult = false)
    {
        if (_busy)
        {
            return;
        }

        if (!keepResult)
        {
            _result = "";
            _thumbnails?.Clear(); // asked to look again: read them again too
        }

        string folder = _folder.Text.Trim();
        if (folder.Length == 0 || !Directory.Exists(folder))
        {
            _rows = [];
            _root = "";
            _loaded = folder.Length > 0;
            ShowRows();
            _status.Text = folder.Length == 0 ? "Choose a folder, usually the library." : "This folder does not exist.";
            return;
        }

        _busy = true;
        _look.Enabled = false;
        _status.Text = "Looking for files set aside...";
        try
        {
            bool byMonth = _settings.GroupByMonth;
            List<ReviewRow> Read(IEnumerable<string> sides) =>
                [.. ReviewFolders.FindIn(sides).Select(i => new ReviewRow(i, Describe(i, byMonth), i.Kept is { } k && File.Exists(k) ? k : null))];

            _root = folder;
            FolderIndex? known = LibraryIndex.Known(folder);
            if (known is not null)
            {
                // The folders found last time, read at once; then a walk for folders added since.
                _rows = await Task.Run(() => Read(known.SideFolders));
                ShowRows();
                _status.Text = "Looking for new folders set aside...";
            }

            FolderIndex fresh = await Task.Run(() => LibraryIndex.Refresh(folder));
            if (known is null || !fresh.SideFolders.SequenceEqual(known.SideFolders, StringComparer.OrdinalIgnoreCase))
            {
                _rows = await Task.Run(() => Read(fresh.SideFolders));
            }

            _loaded = true;
            _settings.ReviewFolder = string.Equals(folder, _settings.LibraryPath, StringComparison.OrdinalIgnoreCase) ? "" : folder;
            _save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _rows = [];
            _status.Text = ex.Message;
        }
        finally
        {
            _busy = false;
            _look.Enabled = true;
        }

        ShowRows();
    }

    /// <summary>Where Back would put the file, for the list: relative to the folder looked at.</summary>
    private static string Describe(ReviewItem item, bool byMonth)
    {
        try
        {
            return ReviewFolders.BackTarget(item, byMonth) is { } target ? target : "not known";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "not known";
        }
    }

    private void ShowRows()
    {
        _thumbnails ??= CreateThumbnails();
        _thumbnails.KeepOnly(_rows.SelectMany(PicturesOf).Select(p => p.Path));
        int thumb = LogicalToDeviceUnits(ThumbLogical);
        _grid.Columns[ThumbColumn]!.Width = thumb + 8;
        _grid.Columns[KeptColumn]!.Width = thumb + 8;
        _grid.Columns[KeptColumn]!.Visible = _rows.Any(r => r.Kept is not null);
        _grid.RowTemplate.Height = thumb + 8;

        _filters.Controls.Clear();
        _filterLinks.Clear();
        _filters.Controls.Add(new Label { Text = "Show:", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(0, 2, 6, 2) });
        AddFilter(null, $"All ({_rows.Count(r => !r.Item.Reviewed)})");
        foreach (string folder in ReviewFolders.Folders)
        {
            AddFilter(folder, $"{folder} ({_rows.Count(r => !r.Item.Reviewed && r.Item.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase))})");
        }

        AddFilter("Reviewed", $"Reviewed ({_rows.Count(r => r.Item.Reviewed)})");
        Theme.Recolor(_filters, Theme.Current);
        Filter(_filter);
    }

    private void AddFilter(string? key, string text)
    {
        LinkLabel link = Link(text);
        link.LinkBehavior = LinkBehavior.HoverUnderline; // an underline would hide the "_" of the folder names
        link.LinkClicked += (_, _) => Filter(key);
        _filterLinks[key ?? ""] = link;
        _filters.Controls.Add(link);
    }

    /// <summary>Shows the files of one folder, the reviewed ones, or all the others.</summary>
    private void Filter(string? key)
    {
        _filter = key;
        foreach ((string k, LinkLabel link) in _filterLinks)
        {
            link.LinkVisited = k == (key ?? "");
        }

        HashSet<string> wasChecked = [.. CheckedItems().Select(i => i.Path)]; // kept when the list is read again
        IEnumerable<ReviewRow> shown = key switch
        {
            null => _rows.Where(r => !r.Item.Reviewed),
            "Reviewed" => _rows.Where(r => r.Item.Reviewed),
            _ => _rows.Where(r => !r.Item.Reviewed && r.Item.Folder.Equals(key, StringComparison.OrdinalIgnoreCase)),
        };
        _grid.Rows.Clear();
        // Filled before they are added, all at once: a row added and then filled tells of each value as a change and makes the
        // grid measure its columns again, which froze the window with a few thousand files.
        _grid.Rows.AddRange([.. shown.Select(row => CreateRow(row, wasChecked.Contains(row.Item.Path)))]);

        _listCard.Visible = true;
        UpdateChecked();
        // The pictures further down too, so that they are there when scrolling; then those of the other filters.
        _thumbnails?.Preload(shown.Concat(_rows).SelectMany(PicturesOf));
    }

    private DataGridViewRow CreateRow(ReviewRow row, bool isChecked)
    {
        var line = new DataGridViewRow { Height = _grid.RowTemplate.Height, Tag = row };
        line.CreateCells(_grid);
        line.Cells[_grid.Columns[CheckColumn]!.Index].Value = isChecked;
        line.Cells[_grid.Columns["File"]!.Index].Value = row.Item.Name;
        line.Cells[_grid.Columns["File"]!.Index].ToolTipText = row.Item.Path;
        line.Cells[_grid.Columns["Folder"]!.Index].Value = Relative(Path.GetDirectoryName(row.Item.Path)!);
        line.Cells[_grid.Columns["Why"]!.Index].Value = row.Item.Reason;
        line.Cells[_grid.Columns["Back"]!.Index].Value = row.Target == "not known" ? row.Target : Relative(row.Target);
        return line;
    }

    private static IEnumerable<(string Path, bool IsVideo)> PicturesOf(ReviewRow row)
    {
        yield return (row.Item.Path, row.Item.IsVideo);
        if (row.Kept is { } kept)
        {
            yield return (kept, VideoCompressor.IsVideo(kept));
        }
    }

    private string Relative(string path) => _root.Length > 0 ? Path.GetRelativePath(_root, path) : path;

    private ThumbnailLoader CreateThumbnails()
    {
        var loader = new ThumbnailLoader(LogicalToDeviceUnits(ThumbLogical), () => _gate.Running is not null);
        _gate.Ended += (_, _) => loader.Continue();
        loader.Loaded += (_, _) => _grid.Invalidate();
        return loader;
    }

    private void OnCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || _thumbnails is null || _grid.Rows[e.RowIndex].Tag is not ReviewRow row)
        {
            return;
        }

        // Asked for only for rows shown, so a long list opens at once.
        switch (_grid.Columns[e.ColumnIndex].Name)
        {
            case ThumbColumn:
                e.Value = _thumbnails.Get(row.Item.Path, row.Item.IsVideo);
                e.FormattingApplied = true;
                break;
            case KeptColumn:
                e.Value = row.Kept is { } kept ? _thumbnails.Get(kept, VideoCompressor.IsVideo(kept)) : null;
                e.FormattingApplied = true;
                break;
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        _thumbnails?.RefreshPlaceholders();
        _grid.Invalidate();
    }

    private void SetShownChecked(bool value)
    {
        _checkingAll = true; // the count once at the end, not after every box
        foreach (DataGridViewRow row in _grid.Rows)
        {
            row.Cells[CheckColumn].Value = value;
        }

        _checkingAll = false;
        UpdateChecked();
    }

    private List<ReviewItem> CheckedItems() =>
        [.. _grid.Rows.Cast<DataGridViewRow>().Where(r => r.Cells[CheckColumn].Value is true).Select(r => ((ReviewRow)r.Tag!).Item)];

    private void UpdateChecked()
    {
        List<ReviewItem> items = CheckedItems();
        bool any = items.Count > 0 && !_busy;
        _explorer.Enabled = any;
        _keep.Enabled = any && items.Any(i => !i.Reviewed);
        _back.Enabled = any;
        string? noBin = ReviewFolders.WhyNotRecycle(items); // worked out while listing: no disk access per click
        _recycle.Enabled = any && noBin is null;
        _note.ForeColor = noBin is null ? Theme.Muted : Theme.Warning;
        _note.Text = noBin ?? _result;

        bool empty = !_busy && _root.Length > 0 && _rows.Count == 0;
        _goSort.Visible = empty;
        if (empty && noBin is null && _result.Length == 0)
        {
            _note.Text = "Nothing set aside here. Sort new files sends doubtful files, memes and exact copies to these folders; " +
                "Near duplicates sends lesser copies.";
        }

        if (!_busy && _root.Length > 0)
        {
            _status.Text = _grid.Rows.Count == 0
                ? "Nothing set aside here."
                : $"{items.Count} of {_grid.Rows.Count} checked";
        }
    }

    private void OpenInExplorer()
    {
        if (CheckedItems().FirstOrDefault() is { } item)
        {
            FileMenu.ShowInFolder(item.Path);
        }
    }

    private async Task ActAsync(ReviewAction action)
    {
        List<ReviewItem> items = CheckedItems();
        if (items.Count == 0 || _busy)
        {
            return;
        }

        using IDisposable? turn = _gate.TryStart("Reviewing files", "Review folders");
        if (turn is null)
        {
            MessageBox.Show(FindForm(), _gate.BusyMessage, Product, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        string? question = action switch
        {
            ReviewAction.Back => $"Move {Wording.Plural(items.Count, "file")} back to where the list says? Nothing is overwritten.",
            ReviewAction.Recycle => $"Move {Wording.Plural(items.Count, "file")} to the Recycle Bin? You can restore them from there." +
                Environment.NewLine + Environment.NewLine + "If Windows ever asks to delete a file for good, choose No.",
            _ => null,
        };
        if (question is not null &&
            MessageBox.Show(FindForm(), question, Product, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
        {
            return;
        }

        _busy = true;
        Cursor = Cursors.WaitCursor;
        SetLocked(true);
        UpdateChecked();
        string noun = action switch { ReviewAction.Recycle => "Moving to the Recycle Bin", ReviewAction.Back => "Moving back", _ => "Keeping" };
        _bar.Maximum = Math.Max(1, items.Count);
        _bar.Value = 0;
        _bar.Visible = true;
        _status.Text = $"{noun}: 0 of {items.Count}...";
        DateTime started = DateTime.UtcNow;
        Action<int, int> progress = (done, total) => BeginInvoke(() =>
        {
            if (!_busy)
            {
                return; // a late report after the action ended
            }

            _bar.Value = done;
            _gate.Report((double)done / Math.Max(1, total));
            string left = ProgressEstimate.Remaining(done, total, DateTime.UtcNow - started) is { } r
                ? ", " + ProgressEstimate.DescribeRemaining(r)
                : "";
            _status.Text = $"{noun}: {done} of {total}{left}";
        });
        string root = _root;
        bool byMonth = _settings.GroupByMonth;
        ReviewFolders.OwnerWindow = FindForm()?.Handle ?? IntPtr.Zero; // a question from Windows shows over this window
        try
        {
            await (_thumbnails?.PauseAsync() ?? Task.CompletedTask); // a file being read cannot be moved
            ReviewOutcome outcome = await Task.Run(() => action switch
            {
                ReviewAction.Back => ReviewFolders.MoveBack(root, items, byMonth, progress: progress),
                ReviewAction.Recycle => ReviewFolders.MoveToRecycleBin(root, items, progress: progress),
                _ => ReviewFolders.KeepHere(items),
            });
            _result = ReviewFolders.Describe(outcome, action switch
            {
                ReviewAction.Back => ReviewVerb.Back,
                ReviewAction.Recycle => ReviewVerb.Recycled,
                _ => ReviewVerb.Kept,
            });
        }
        catch (Exception ex)
        {
            // Whatever went wrong, what was done is in the log; the list below shows where the files are now.
            _gate.ReportFailure();
            _result = $"Stopped by an error: {ex.Message} What was done is in {ReviewFolders.LogFileName}.";
        }
        finally
        {
            _busy = false;
            _bar.Visible = false;
            SetLocked(false);
            Cursor = Cursors.Default;
            _thumbnails?.Resume();
        }

        await LookAsync(keepResult: true);
    }

    /// <summary>While files are moving the list cannot be changed: no ticking, no filters, no other folder.</summary>
    private void SetLocked(bool locked)
    {
        _grid.ReadOnly = locked;
        _checkAll.Enabled = _uncheckAll.Enabled = !locked;
        _filters.Enabled = !locked;
        _folder.Enabled = _browse.Enabled = !locked;
    }

    private void UpdateAcceptButton()
    {
        if (FindForm() is { } form && Visible)
        {
            form.AcceptButton = RunButton;
        }
    }

    /// <summary>A file and where Back would put it ("not known" when it cannot be told).</summary>
    /// <summary>A file, where Back would put it ("not known" when it cannot be told) and the original it copies, if there.</summary>
    private sealed record ReviewRow(ReviewItem Item, string Target, string? Kept);
}
