using System.Diagnostics;

namespace MediaDirectory;

/// <summary>
/// The "Sort new files" section. First a folder and the cleanup steps; while sorting, the progress, where the files are
/// going and the last few moves; at the end the same counts with links to the folders.
/// </summary>
internal sealed class SortView : UserControl, IShortcutPage
{
    private const string Product = "Media Directory";
    private readonly OperationGate _gate;

    private readonly AppSettings _settings;
    private readonly Action _save;

    // Choosing.
    private readonly TableLayoutPanel _setup = Stack();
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
    private readonly CheckBox _duplicates = OptionCheck("Exact duplicates");
    private readonly CheckBox _review = OptionCheck("Doubtful files");
    private readonly CheckBox _classifier = OptionCheck("Memes and flyers");
    private readonly CheckBox _byMonth = OptionCheck("Group by month");

    // Sorting and done.
    private readonly TableLayoutPanel _run = Stack();
    private readonly Label _intro;
    private readonly Label _progressTitle = new() { AutoSize = true, Font = Theme.Heading, ForeColor = Theme.Text, Anchor = AnchorStyles.Left };
    private readonly Label _timeLeft = new() { AutoSize = true, Font = Theme.Small, ForeColor = Theme.Muted, Anchor = AnchorStyles.Right };
    private readonly ThinProgressBar _bar = new();
    private readonly Label _current = new()
    {
        Dock = DockStyle.Fill,
        AutoSize = false,
        Height = 22,
        AutoEllipsis = true,
        Font = Theme.Mono,
        ForeColor = Theme.Muted,
    };
    private readonly LinkLabel _openLog = new() { Text = "Open the run log", AutoSize = true, Visible = false };
    private readonly Label _notes = new() { AutoSize = true, Dock = DockStyle.Fill, Font = Theme.Small, ForeColor = Theme.Warning, Visible = false };
    private readonly Tile _dayTile = new("Day folders", null, SortDestination.DayFolder);
    private readonly Tile _duplicatesTile = new(MediaOrganizer.DuplicatesFolder, MediaOrganizer.DuplicatesFolder, SortDestination.Duplicates);
    private readonly Tile _reviewTile = new(MediaOrganizer.ReviewFolder, MediaOrganizer.ReviewFolder, SortDestination.Review);
    private readonly Tile _classifiedTile = new(MediaOrganizer.ClassifiedFolder, MediaOrganizer.ClassifiedFolder, SortDestination.Classified);
    private readonly Card _recentCard = new();
    private readonly Card _listCard = new();
    private readonly Label _listTitle = new() { AutoSize = true, Font = Theme.Strong, Anchor = AnchorStyles.Left };
    private readonly LinkLabel _showAll = new() { Text = "Show all", AutoSize = true, Anchor = AnchorStyles.Right };
    private readonly Panel _body = new() { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
    private readonly DataGridView _list = new()
    {
        Dock = DockStyle.Top,
        Height = 320, // until FitList gives it the height left in the window
        ReadOnly = true,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        BackgroundColor = Theme.Card,
        BorderStyle = BorderStyle.None,
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
        GridColor = Theme.Separator,
        EnableHeadersVisualStyles = false,
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
        Margin = new Padding(0, 6, 0, 0),
    };
    private readonly (Label File, Label Destination)[] _recent = new (Label, Label)[3];
    private readonly Queue<SortMove> _recentMoves = new();

    // Footer.
    private readonly Label _status = new()
    {
        Dock = DockStyle.Fill,
        AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = Theme.Muted,
        Font = Theme.Small,
    };
    private readonly Button _start = Theme.PrimaryButton("Sort files");
    private readonly Button _cancel = Theme.SecondaryButton("Cancel");
    private readonly Button _again = Theme.PrimaryButton("Sort another folder");
    private readonly Button _previewButton = Theme.SecondaryButton("Preview only");
    private readonly Button _back = Theme.SecondaryButton("Back");
    private readonly Button _saveList = Theme.SecondaryButton("Save the list...");
    private readonly Button _sortThese = Theme.PrimaryButton("Sort these files");
    private readonly FolderBrowserDialog _dialog = new();

    private CancellationTokenSource? _cancellation;
    private OrganizeOptions? _options;
    private Stopwatch? _sortingClock;
    private OrganizeSummary? _preview;

    public SortView(AppSettings settings, Action save, OperationGate gate)
    {
        _settings = settings;
        _save = save;
        _gate = gate;
        Dock = DockStyle.Fill;
        BackColor = Theme.Content;
        Font = Theme.Body;

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(36, 28, 36, 20) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(Theme.TitleLabel("Sort new files"));
        _intro = Theme.MutedLabel("");
        _intro.Margin = new Padding(0, 0, 0, 18);
        root.Controls.Add(_intro);

        BuildSetup();
        BuildRun();
        _setup.Dock = _run.Dock = DockStyle.Top;
        _body.Controls.Add(_run);
        _body.Controls.Add(_setup);
        root.Controls.Add(_body);
        // The list takes the height the window leaves it, so making the window taller shows more files.
        _body.Resize += (_, _) => FitList();
        _listCard.LocationChanged += (_, _) => FitList();
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        root.Controls.Add(Theme.Line(Theme.Border));
        Button[] buttons = [_cancel, _back, _saveList, _previewButton, _sortThese, _again, _start];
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
        Controls.Add(root);

        _duplicates.Checked = settings.DetectDuplicates;
        _review.Checked = settings.FlagSuspicious;
        _classifier.Checked = settings.UseClassifier;
        _byMonth.Checked = settings.GroupByMonth;
        RefreshRecentFolders();
        _folder.Text = settings.RecentFolders.FirstOrDefault() ?? "";

        _duplicates.CheckedChanged += (_, _) => Store(() => _settings.DetectDuplicates = _duplicates.Checked);
        _review.CheckedChanged += (_, _) => Store(() => _settings.FlagSuspicious = _review.Checked);
        _classifier.CheckedChanged += (_, _) => Store(() => _settings.UseClassifier = _classifier.Checked);
        _byMonth.CheckedChanged += (_, _) => Store(() => _settings.GroupByMonth = _byMonth.Checked);
        _browse.Click += (_, _) => Browse();
        _start.Click += async (_, _) => await RunAsync(preview: false);
        _previewButton.Click += async (_, _) => await RunAsync(preview: true);
        _sortThese.Click += async (_, _) => await RunAsync(preview: false);
        _back.Click += (_, _) => ShowSetup();
        _saveList.Click += (_, _) => SaveList();
        _showAll.LinkClicked += (_, _) => ShowList(null);
        _cancel.Click += (_, _) => Cancel();
        _again.Click += (_, _) => ShowSetup();
        _openLog.LinkClicked += (_, _) => OpenLog();
        ShowSetup();
    }

    public bool IsBusy => _cancellation is not null;

    public void FocusFind()
    {
        if (_setup.Visible)
        {
            _folder.Focus();
        }
    }

    public bool ReadAgain() => false;

    public bool CancelRunning()
    {
        if (!IsBusy || !_cancel.Enabled)
        {
            return false;
        }

        Cancel();
        return true;
    }

    /// <summary>
    /// The button Enter presses: start, or go back once a run is shown. None while running, nor after a preview, where
    /// Enter must not start moving files.
    /// </summary>
    public Button? RunButton => IsBusy ? null : _setup.Visible ? _start : _again.Visible ? _again : null;

    /// <summary>Reloads the recent folders, which can be cleared from Settings.</summary>
    public void RefreshRecentFolders()
    {
        string text = _folder.Text;
        _folder.Items.Clear();
        _folder.Items.AddRange([.. _settings.RecentFolders]);
        _folder.Text = text;
    }

    /// <summary>Raised when the library is chosen here (first use), so the window shows it.</summary>
    public event EventHandler? LibraryChosen;

    /// <summary>Shown while there is no library: duplicates are found against it, so it comes first.</summary>
    private readonly Card _libraryCard = new();

    /// <summary>Shows the "choose your library" card while the library is not set or not there.</summary>
    public void RefreshLibraryCard() =>
        _libraryCard.Visible = _settings.LibraryPath.Length == 0 || !Directory.Exists(_settings.LibraryPath);

    private void BuildSetup()
    {
        _libraryCard.AddRow(new Label { Text = "Choose your library first", Font = Theme.Strong, AutoSize = true, Margin = new Padding(0, 0, 0, 4) });
        _libraryCard.AddRow(Theme.MutedLabel(
            "The library is the folder with all your photos and videos already sorted, such as D:\\Pictures. New files are " +
            "compared with it to find exact duplicates.", Theme.Small));
        Button choose = Theme.PrimaryButton("Choose library folder...");
        choose.Dock = DockStyle.Left; // its own width, not the card's
        choose.Margin = new Padding(0, 8, 0, 0);
        choose.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { Description = "Choose the library: the folder with your sorted photos and videos" };
            if (dialog.ShowDialog(FindForm()) == DialogResult.OK)
            {
                _settings.LibraryPath = dialog.SelectedPath;
                _save();
                RefreshLibraryCard();
                LibraryChosen?.Invoke(this, EventArgs.Empty);
            }
        };
        _libraryCard.AddRow(choose);
        _setup.Controls.Add(_libraryCard);

        var folderCard = new Card();
        folderCard.AddRow(new Label { Text = "Folder to sort", Font = Theme.Strong, AutoSize = true, Margin = new Padding(0, 0, 0, 6) });
        var folderRow = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = Padding.Empty };
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        folderRow.Controls.Add(_folder, 0, 0);
        folderRow.Controls.Add(_browse, 1, 0);
        folderCard.AddRow(folderRow);
        folderCard.AddRow(Theme.MutedLabel("Only the files directly inside the folder are sorted; its subfolders are left alone.", Theme.Small));
        _setup.Controls.Add(folderCard);

        var options = new Card { Padding = new Padding(18, 8, 18, 8) };
        options.AddRow(OptionRow(_duplicates, "Against the library and each other", MediaOrganizer.DuplicatesFolder));
        options.AddRow(Theme.Line(Theme.Separator));
        options.AddRow(OptionRow(_review, "Screenshots, stickers, no EXIF and low resolution", MediaOrganizer.ReviewFolder));
        options.AddRow(Theme.Line(Theme.Separator));
        options.AddRow(OptionRow(_classifier, "Faces and text, checked on this computer", MediaOrganizer.ClassifiedFolder));
        options.AddRow(Theme.Line(Theme.Separator));
        options.AddRow(OptionRow(_byMonth, @"yyyy-MM\yyyy-MM-dd instead of yyyy-MM-dd", null));
        _setup.Controls.Add(options);
    }

    private void BuildRun()
    {
        var progress = new Card();
        var heading = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = Padding.Empty };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        heading.Controls.Add(_progressTitle, 0, 0);
        heading.Controls.Add(_timeLeft, 1, 0);
        progress.AddRow(heading);
        progress.AddRow(_bar);
        progress.AddRow(_current);
        progress.AddRow(_openLog);
        _bar.AccessibleName = "Sorting progress";
        _run.Controls.Add(progress);

        var tiles = new TableLayoutPanel { ColumnCount = 4, AutoSize = true, Dock = DockStyle.Top, Margin = Padding.Empty };
        Tile[] all = [_dayTile, _duplicatesTile, _reviewTile, _classifiedTile];
        for (int i = 0; i < all.Length; i++)
        {
            tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            all[i].Card.Margin = new Padding(i == 0 ? 0 : 6, 0, i == all.Length - 1 ? 0 : 6, 16);
            all[i].Card.Dock = DockStyle.Fill; // same height for all four
            Tile tile = all[i];
            tile.Open.LinkClicked += (_, e) =>
            {
                if (_preview is not null)
                {
                    ShowList(tile.Kind);
                }
                else
                {
                    OpenFolder((string?)e.Link?.LinkData);
                }
            };
            tiles.Controls.Add(all[i].Card, i, 0);
        }

        _run.Controls.Add(tiles);
        _notes.Margin = new Padding(2, 0, 0, 12);
        _run.Controls.Add(_notes);

        _recentCard.AddRow(new Label { Text = "Just now", Font = Theme.Strong, AutoSize = true, Margin = new Padding(0, 0, 0, 4) });
        for (int i = 0; i < _recent.Length; i++)
        {
            var row = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = new Padding(0, 2, 0, 2) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var file = new Label { AutoSize = false, Height = 22, Dock = DockStyle.Fill, AutoEllipsis = true, Font = Theme.Mono, TextAlign = ContentAlignment.MiddleLeft };
            var destination = new Label { AutoSize = true, Font = Theme.Small, ForeColor = Theme.Muted, Anchor = AnchorStyles.Right };
            row.Controls.Add(file, 0, 0);
            row.Controls.Add(destination, 1, 0);
            _recentCard.AddRow(row);
            _recent[i] = (file, destination);
        }

        _run.Controls.Add(_recentCard);

        var listHeading = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = Padding.Empty };
        listHeading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        listHeading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        listHeading.Controls.Add(_listTitle, 0, 0);
        listHeading.Controls.Add(_showAll, 1, 0);
        _listCard.AddRow(listHeading);
        _list.Columns.Add("file", "File");
        _list.Columns.Add("destination", "Would go to");
        _list.Columns.Add("reason", "Why");
        _list.Columns[0].FillWeight = 35;
        _list.Columns[1].FillWeight = 20;
        _list.Columns[2].FillWeight = 45;
        _list.ColumnHeadersDefaultCellStyle.Font = Theme.Strong;
        Theme.StyleGrid(_list);
        _list.Columns[0].DefaultCellStyle.Font = Theme.Mono;
        _list.AccessibleName = "Where each file would go";
        // The files are still in the folder during a preview: they can be opened or shown in Explorer.
        FileMenu.Attach(_list, row => _list.Rows[row].Tag as string);
        _listCard.AddRow(_list);
        _run.Controls.Add(_listCard);
    }

    /// <summary>Gives the list the height left under it in the page, never less than about 4 rows.</summary>
    private void FitList()
    {
        if (!_run.Visible || !_listCard.Visible)
        {
            return;
        }

        int listTop = _run.Top - _body.AutoScrollPosition.Y + _listCard.Top + _list.Top;
        int below = _listCard.Padding.Bottom + _listCard.Margin.Bottom;
        int height = Math.Max(LogicalToDeviceUnits(130), _body.ClientSize.Height - listTop - below - 1);
        if (_list.Height != height)
        {
            _list.Height = height;
        }
    }

    private static TableLayoutPanel Stack()
    {
        var stack = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Margin = Padding.Empty };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return stack;
    }

    internal static CheckBox OptionCheck(string text) =>
        new() { Text = text, Font = Theme.Strong, AutoSize = true, Margin = new Padding(0, 4, 0, 0) };

    /// <summary>A check box with its explanation under it and, on the right, the folder its files go to.</summary>
    internal static TableLayoutPanel OptionRow(CheckBox check, string description, string? folder)
    {
        var row = new TableLayoutPanel { ColumnCount = 2, RowCount = 2, AutoSize = true, Margin = new Padding(0, 4, 0, 4) };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.Controls.Add(check, 0, 0);
        Label text = Theme.MutedLabel(description, Theme.Small);
        text.Margin = new Padding(20, 0, 0, 4);
        row.Controls.Add(text, 0, 1);
        if (folder is not null)
        {
            Label chip = Theme.Chip(folder);
            row.Controls.Add(chip, 1, 0);
            row.SetRowSpan(chip, 2);
        }

        return row;
    }

    private void Store(Action change)
    {
        change();
        _save();
    }

    private void Browse()
    {
        if (Directory.Exists(_folder.Text.Trim()))
        {
            _dialog.InitialDirectory = _folder.Text.Trim();
        }

        if (_dialog.ShowDialog(FindForm()) == DialogResult.OK)
        {
            _folder.Text = _dialog.SelectedPath;
        }
    }

    private void ShowSetup()
    {
        RefreshLibraryCard();
        _intro.Text = "Moves every photo and video of a folder into a day folder, after taking out duplicates and doubtful files.";
        _setup.Visible = true;
        _run.Visible = false;
        _preview = null;
        ShowButtons(_start, _previewButton);
        _status.Text = _settings.LastSortTime is DateTime when && _settings.LastSortSummary is { } summary
            ? $"Last run: {when:g}, {summary}"
            : "";
        UpdateAcceptButton();
    }

    private void ShowButtons(params Button[] shown)
    {
        foreach (Button button in new[] { _cancel, _back, _saveList, _previewButton, _sortThese, _again, _start })
        {
            button.Visible = shown.Contains(button);
        }
    }

    private void ShowRunning(OrganizeOptions options)
    {
        _intro.Text = options.DryRun
            ? $"Previewing {options.Directory}. Nothing is moved."
            : $"Sorting {options.Directory}. The other sections can be used meanwhile.";
        _setup.Visible = false;
        _run.Visible = true;
        _listCard.Visible = false;
        _preview = null;
        ShowButtons(_cancel);
        _cancel.Enabled = true;
        _status.Text = options.DryRun
            ? "A preview only reads the files."
            : "If you cancel, the files already moved stay where they went. Every move is in the run log.";
        _progressTitle.Text = "Starting...";
        _timeLeft.Text = "";
        _current.Text = "";
        _current.Font = Theme.Mono;
        _openLog.Visible = false;
        _notes.Visible = false;
        _bar.Indeterminate = true;
        _recentMoves.Clear();
        ShowRecent();
        _sortingClock = null;

        _dayTile.Show(0, "in day folders", enabled: true);
        _duplicatesTile.Show(0, "exact copies", options.DetectDuplicates);
        _reviewTile.Show(0, "doubtful, to check later", options.FlagSuspicious);
        _classifiedTile.Show(0, "text without faces", options.UseClassifier);
        foreach (Tile tile in new[] { _dayTile, _duplicatesTile, _reviewTile, _classifiedTile })
        {
            tile.SetFolder(options.Directory);
            tile.Open.Text = "Open folder";
            tile.Open.Visible = !options.DryRun;
        }

        UpdateAcceptButton();
    }

    private void ShowProgress(SortProgress p)
    {
        switch (p.Stage)
        {
            case SortStage.Indexing:
                _progressTitle.Text = "Indexing the library to find duplicates...";
                _bar.Indeterminate = true;
                break;
            case SortStage.PreparingClassifier:
                _progressTitle.Text = "Preparing the classifier (faces and text)...";
                _bar.Indeterminate = true;
                break;
            default:
                _sortingClock ??= Stopwatch.StartNew();
                _bar.Indeterminate = false;
                _bar.Maximum = Math.Max(1, p.Total);
                _bar.Value = p.Done;
                _gate.Report(p.Total > 0 ? (double)p.Done / p.Total : 0); // the taskbar button too
                if (p.CurrentFile is not null)
                {
                    _progressTitle.Text = $"Reading {p.Done + 1} of {p.Total} files";
                    _current.Text = p.CurrentFile;
                    _timeLeft.Text = ProgressEstimate.Remaining(p.Done, p.Total, _sortingClock.Elapsed) is { } left
                        ? ProgressEstimate.DescribeRemaining(left)
                        : "";
                }

                break;
        }

        ShowCounts(p.Counts);
        if (p.LastMove is { } move && !_recentMoves.Contains(move))
        {
            _recentMoves.Enqueue(move);
            while (_recentMoves.Count > _recent.Length)
            {
                _recentMoves.Dequeue();
            }

            ShowRecent();
        }
    }

    private void ShowCounts(OrganizeSummary counts)
    {
        _dayTile.Show(counts.Dated, counts.DayFolders == 1 ? "in 1 day folder" : $"in {counts.DayFolders} day folders", enabled: true);
        _duplicatesTile.Show(counts.Duplicates, null, _options?.DetectDuplicates ?? true);
        _reviewTile.Show(counts.Review, null, _options?.FlagSuspicious ?? true);
        _classifiedTile.Show(counts.Classified, null, _options?.UseClassifier ?? true);

        IReadOnlyList<string> notes = SortReport.Notes(counts, preview: _options is { DryRun: true });
        _notes.Text = string.Join(Environment.NewLine, notes);
        _notes.Visible = notes.Count > 0;
    }

    private void ShowRecent()
    {
        SortMove[] moves = [.. _recentMoves.Reverse()];
        for (int i = 0; i < _recent.Length; i++)
        {
            _recent[i].File.Text = i < moves.Length ? moves[i].FileName : "";
            _recent[i].Destination.Text = i < moves.Length ? moves[i].Destination : "";
        }

        _recentCard.Visible = moves.Length > 0;
    }

    private void ShowFinished(OrganizeSummary summary, TimeSpan elapsed)
    {
        _bar.Indeterminate = false;
        _bar.Maximum = Math.Max(1, summary.Total);
        _bar.Value = summary.Processed;
        _timeLeft.Text = "";
        _progressTitle.Text = summary.Cancelled
            ? $"Cancelled after {summary.Processed} of {Wording.Plural(summary.Total, "file")}"
            : summary.Total == 0
                ? "No photos or videos in this folder"
                : $"Done: {Wording.Plural(summary.Total, "file")} in {ProgressEstimate.Duration(elapsed)}";
        _current.Font = Theme.Small;
        _current.Text = summary.Cancelled && summary.Total > summary.Processed
            ? $"{Wording.Plural(summary.Total - summary.Processed, "file")} not reached: still in the folder."
            : summary.LibraryFiles > 0 ? $"Compared with {Wording.Plural(summary.LibraryFiles, "library file")}." : "";
        _openLog.Visible = File.Exists(LogPath());
        ShowCounts(summary);
        _intro.Text = summary.Cancelled ? $"Stopped sorting {_options?.Directory}." : $"Sorted {_options?.Directory}.";
        _status.Text = "";
        ShowButtons(_again);
        UpdateAcceptButton();
    }

    private void ShowPreview(OrganizeSummary summary, TimeSpan elapsed)
    {
        _preview = summary;
        _bar.Indeterminate = false;
        _bar.Maximum = Math.Max(1, summary.Total);
        _bar.Value = summary.Processed;
        _timeLeft.Text = "";
        _progressTitle.Text = summary.Cancelled
            ? $"Preview stopped after {summary.Processed} of {Wording.Plural(summary.Total, "file")}. Nothing was moved."
            : summary.Total == 0
                ? "No photos or videos in this folder"
                : $"Preview of {Wording.Plural(summary.Total, "file")} in {ProgressEstimate.Duration(elapsed)}. Nothing was moved.";
        _current.Font = Theme.Small;
        _current.Text = "Sort these files to do it for real; the files are looked at again then.";
        _openLog.Visible = false;
        ShowCounts(summary);
        foreach (Tile tile in new[] { _dayTile, _duplicatesTile, _reviewTile, _classifiedTile })
        {
            tile.Open.Text = "Show these";
            tile.Open.Visible = true;
        }

        _recentCard.Visible = false;
        _listCard.Visible = summary.Moves.Count > 0;
        ShowList(null);
        BeginInvoke(FitList); // once the tiles and notes above it have their final height
        _intro.Text = $"Preview of {_options?.Directory}.";
        _status.Text = "";
        ShowButtons(_back, _saveList, _sortThese);
        _sortThese.Enabled = summary.Total > 0;
        UpdateAcceptButton();
    }

    /// <summary>Fills the list with the preview's decisions, all of them or those of one destination.</summary>
    private void ShowList(SortDestination? kind)
    {
        if (_preview is null)
        {
            return;
        }

        List<SortMove> moves = [.. _preview.Moves.Where(m => kind is null || m.Kind == kind)];
        string folder = _options?.Directory ?? "";
        _list.Rows.Clear();
        _list.Rows.AddRange([.. moves.Select(m =>
        {
            var row = new DataGridViewRow { Tag = Path.Combine(folder, m.FileName) };
            row.CreateCells(_list, m.FileName, m.Destination, m.Reason);
            return row;
        })]);
        _listTitle.Text = kind switch
        {
            null => $"Where each file would go ({moves.Count})",
            SortDestination.DayFolder => $"Files that would go to day folders ({moves.Count})",
            _ => $"Files that would go to {moves.FirstOrDefault()?.Destination ?? kind.ToString()} ({moves.Count})",
        };
        _showAll.Visible = kind is not null;
    }

    private void SaveList()
    {
        if (_preview is null)
        {
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Filter = "CSV files (*.csv)|*.csv",
            FileName = $"preview of {Path.GetFileName(Path.TrimEndingDirectorySeparator(_options?.Directory ?? "folder"))} {DateTime.Now:yyyy-MM-dd}.csv",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
        {
            return;
        }

        try
        {
            File.WriteAllText(dialog.FileName, MediaOrganizer.MovesCsv(_preview.Moves), new System.Text.UTF8Encoding(true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(FindForm(), ex.Message, Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ShowError(Exception ex)
    {
        _bar.Indeterminate = false;
        _timeLeft.Text = "";
        _progressTitle.Text = "Stopped by an error";
        _current.Font = Theme.Small;
        _current.Text = ex.Message;
        _openLog.Visible = _options is { DryRun: false } && File.Exists(LogPath());
        _status.Text = "";
        ShowButtons(_again);
        UpdateAcceptButton();
    }

    /// <summary>
    /// The options of the next run. After a preview, "Sort these files" repeats exactly what was previewed (folder, library
    /// and checkboxes, even if Settings changed the library meanwhile), so the files go where the list showed.
    /// </summary>
    internal static OrganizeOptions NextOptions(OrganizeOptions? previewed, OrganizeOptions fromPage, bool preview) =>
        (previewed ?? fromPage) with { DryRun = preview };

    /// <summary>Sorts or previews the folder in the box; after a preview, "Sort these files" sorts the same folder.</summary>
    private async Task RunAsync(bool preview)
    {
        using IDisposable? turn = _gate.TryStart(preview ? "A preview" : "A sort", "Sort new files");
        if (turn is null)
        {
            MessageBox.Show(FindForm(), _gate.BusyMessage, Product, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        OrganizeOptions? previewed = _preview is not null ? _options : null;
        string directory = previewed?.Directory ?? _folder.Text.Trim();
        IWin32Window? owner = FindForm();
        if (directory.Length == 0 || !Directory.Exists(directory))
        {
            MessageBox.Show(owner, "Please select a valid folder first.", Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string library = previewed?.LibraryDirectory ?? _settings.LibraryPath;
        if ((previewed?.DetectDuplicates ?? _duplicates.Checked) && library.Length > 0 && !Directory.Exists(library))
        {
            MessageBox.Show(owner, previewed is null
                    ? $"The library folder {library} does not exist. Change it in Settings."
                    : $"The library folder {library} used by the preview does not exist anymore. Click Back, change it in Settings if needed, and preview again.",
                Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _settings.AddRecentFolder(directory);
        _save();
        RefreshRecentFolders();

        _options = NextOptions(previewed,
            new OrganizeOptions(directory, library, _duplicates.Checked, _review.Checked, _classifier.Checked, _byMonth.Checked), preview);
        var progress = new Progress<SortProgress>(ShowProgress);
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        ShowRunning(_options);
        var clock = Stopwatch.StartNew();
        try
        {
            OrganizeOptions options = _options;
            OrganizeSummary summary = await Task.Run(() => MediaOrganizer.SortAsync(options, progress, cancellation.Token));
            await Task.Yield(); // let the last progress report paint before the final counts
            if (preview)
            {
                ShowPreview(summary, clock.Elapsed);
                return;
            }

            _settings.LastSortTime = DateTime.Now;
            _settings.LastSortSummary = SortReport.ShortSummary(summary);
            _save();
            ShowFinished(summary, clock.Elapsed);
        }
        catch (Exception ex)
        {
            _gate.ReportFailure();
            ShowError(ex);
        }
        finally
        {
            _cancellation = null;
        }
    }

    private void Cancel()
    {
        _cancellation?.Cancel();
        _cancel.Enabled = false;
        _status.Text = "Stopping after the current file...";
    }

    private void UpdateAcceptButton()
    {
        if (FindForm() is { } form && Visible)
        {
            form.AcceptButton = RunButton;
        }
    }

    private string LogPath() => Path.Combine(_options?.Directory ?? "", MediaOrganizer.LogFileName);

    private void OpenLog() => OpenWithShell(LogPath());

    private void OpenFolder(string? path)
    {
        if (path is not null && Directory.Exists(path))
        {
            OpenWithShell(path);
        }
        else
        {
            MessageBox.Show(FindForm(), "That folder does not exist yet: no file went there.", Product, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private void OpenWithShell(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(FindForm(), ex.Message, Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>One destination: its folder name, how many files went there and a link to open it.</summary>
    private sealed class Tile
    {
        private readonly string? _subfolder;
        private readonly Label _count = new() { AutoSize = true, Font = new Font("Segoe UI Semibold", 18f), ForeColor = Theme.Text, Margin = new Padding(0, 2, 0, 0) };
        private readonly Label _note = new() { AutoSize = true, Dock = DockStyle.Fill, Font = Theme.Small, ForeColor = Theme.Muted };

        public Tile(string title, string? subfolder, SortDestination kind)
        {
            _subfolder = subfolder;
            Kind = kind;
            Card = new Card { Padding = new Padding(16, 12, 16, 12) };
            Card.AddRow(new Label { Text = title, AutoSize = true, Font = Theme.Mono, ForeColor = Theme.Text });
            Card.AddRow(_count);
            Card.AddRow(_note);
            Card.AddRow(Open);
        }

        public Card Card { get; }

        public SortDestination Kind { get; }

        public LinkLabel Open { get; } = new() { Text = "Open folder", AutoSize = true, Margin = new Padding(0, 6, 0, 0) };

        public void SetFolder(string root) =>
            Open.Links[0].LinkData = _subfolder is null ? root : Path.Combine(root, _subfolder);

        public void Show(int count, string? note, bool enabled)
        {
            _count.Text = enabled ? count.ToString(System.Globalization.CultureInfo.CurrentCulture) : "Off";
            _count.ForeColor = enabled ? Theme.Text : Theme.Muted;
            if (note is not null)
            {
                _note.Text = enabled ? note : "not checked in this run";
            }
        }
    }
}
