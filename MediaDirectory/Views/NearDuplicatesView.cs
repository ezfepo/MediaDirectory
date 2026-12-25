using System.Diagnostics;

namespace MediaDirectory;

/// <summary>
/// The "Near duplicates" section. First a folder, what to look for (lesser copies, exact copies, memes, doubtful files) in
/// pictures and/or videos, and how close a copy must be; while searching, the progress; then a list per kind, chosen with the
/// tiles. Lesser copies show next to the file they would be kept for, ticked, so the wrong ones can be unticked
/// before anything moves to <c>_similar</c>; the other kinds are in a <see cref="FoundGrid"/>, each with its own folder. "Move both" moves the file it would be kept for as well.
/// Nothing is ever deleted.
/// </summary>
internal sealed class NearDuplicatesView : UserControl, IShortcutPage
{
    private const string Product = "Media Directory";
    private readonly OperationGate _gate;
    private const int ThumbLogical = 150;
    private const string MoveColumn = "Move";
    private const string MoveBothColumn = "MoveBoth";
    private const string KeptColumn = "Kept";
    private const string CopyColumn = "Copy";
    private const string DetailsColumn = "Details";

    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly Label _intro;

    // Choosing.
    private readonly Panel _setupScroll = new() { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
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
    private readonly CheckBox _lesser = SortView.OptionCheck("Lesser copies");
    private readonly CheckBox _exact = SortView.OptionCheck("Exact copies");
    private readonly CheckBox _memes = SortView.OptionCheck("Memes and flyers");
    private readonly CheckBox _doubtful = SortView.OptionCheck("Doubtful files");
    private readonly Card _matching = new();
    private readonly RadioButton _pictures = MediaChoice("Pictures");
    private readonly RadioButton _videos = MediaChoice("Videos");
    private readonly RadioButton _both = MediaChoice("Both");
    private readonly Label _ffmpegWarning = new() { AutoSize = true, Dock = DockStyle.Fill, Font = Theme.Small, ForeColor = Theme.Warning, Visible = false };
    private readonly NumericUpDown _distance = Number(AppSettings.MinDistance, AppSettings.MaxDistance);
    private readonly NumericUpDown _difference = Number(AppSettings.MinDifferencePercent, AppSettings.MaxDifferencePercent);
    private readonly LinkLabel _resetMatching = new() { Text = "Reset to the defaults", AutoSize = true, Margin = new Padding(0, 6, 0, 0) };

    // Searching.
    private readonly TableLayoutPanel _running = Stack();
    private readonly Label _progressTitle = new() { AutoSize = true, Font = Theme.Heading, ForeColor = Theme.Text, Anchor = AnchorStyles.Left };
    private readonly Label _timeLeft = new() { AutoSize = true, Font = Theme.Small, ForeColor = Theme.Muted, Anchor = AnchorStyles.Right };
    private readonly ThinProgressBar _bar = new() { AccessibleName = "Search progress" };
    private readonly Label _progressDetail = new() { AutoSize = true, Dock = DockStyle.Fill, Font = Theme.Small, ForeColor = Theme.Muted };

    // Reviewing.
    private readonly TableLayoutPanel _results = new() { Dock = DockStyle.Fill, ColumnCount = 1, Margin = Padding.Empty };
    private readonly Label _resultTitle = new() { AutoSize = true, Font = Theme.Heading, ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 4) };
    private readonly Label _resultNotes = new() { AutoSize = true, Dock = DockStyle.Fill, Font = Theme.Small, ForeColor = Theme.Muted };
    private readonly FlowLayoutPanel _resultLinks = new() { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 4, 0, 0) };
    private readonly Label _showLabel = new() { Text = "Show:", AutoSize = true, Margin = new Padding(0, 2, 6, 2), ForeColor = Theme.Muted };
    private readonly LinkLabel _showAll = ResultLink("All");
    private readonly LinkLabel _showPictures = ResultLink("Pictures");
    private readonly LinkLabel _showVideos = ResultLink("Videos");
    private readonly LinkLabel _openPictureReport = ResultLink(NearDuplicateSearch.ReportLinkText(SimilarFinder.ReportFileName));
    private readonly LinkLabel _openVideoReport = ResultLink(NearDuplicateSearch.ReportLinkText(VideoSimilarity.ReportFileName));
    private readonly LinkLabel _openSimilar = ResultLink($"Open {SimilarFinder.SimilarFolder}");
    private readonly LinkLabel _openLog = ResultLink("Open the move log");
    private readonly LinkLabel _showKept = ResultLink("Show the files I kept again");
    private readonly TableLayoutPanel _tilesRow = new() { ColumnCount = 4, AutoSize = true, Dock = DockStyle.Top, Margin = Padding.Empty };
    private readonly Dictionary<FindKind, CountTile> _tiles = Enum.GetValues<FindKind>().ToDictionary(k => k, k => new CountTile(LibrarySearch.Title(k)));
    private readonly FoundGrid _files = new();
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
        ShowCellToolTips = false, // they repeated the details, even of the row before when moving with the keyboard
        BackgroundColor = Theme.Card,
        BorderStyle = BorderStyle.None,
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
        GridColor = Theme.Separator,
        EnableHeadersVisualStyles = false,
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
        AccessibleName = "Lesser copies and the files they would be kept for",
        Margin = Padding.Empty,
    };

    // Footer.
    private readonly Label _status = new()
    {
        Dock = DockStyle.Fill,
        AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = Theme.Muted,
        Font = Theme.Small,
    };
    private readonly Button _find = Theme.PrimaryButton("Search");
    private readonly Button _cancel = Theme.SecondaryButton("Cancel");
    private readonly Button _newSearch = Theme.SecondaryButton("New search");
    private readonly Button _checkAll = Theme.SecondaryButton("Check all");
    private readonly Button _uncheckAll = Theme.SecondaryButton("Uncheck all");
    private readonly Button _keep = Theme.SecondaryButton("Keep, don't show again");
    private readonly Button _move = Theme.PrimaryButton("Move");
    private readonly Button[] _buttons;
    private readonly FolderBrowserDialog _dialog = new();

    private ThumbnailLoader? _thumbnails;
    private readonly ContextMenuStrip _pictureMenu = new();
    private CancellationTokenSource? _cancellation;
    private bool _moving;
    private bool _bulk; // many boxes are being set: the count is worked out once, at the end
    private bool _loading;
    private bool? _ffmpegFound;
    private string _root = "";
    private NearDuplicateMedia _searched;
    private FindKind _kind;
    private bool _mixed;
    private HashSet<FindKind> _searchedKinds = [];
    private int _keptCount;
    private List<FoundFile> _found = [];
    private Stopwatch? _stageClock;
    private ScanStage? _stage;

    public NearDuplicatesView(AppSettings settings, Action save, OperationGate gate)
    {
        _settings = settings;
        _save = save;
        _gate = gate;
        Dock = DockStyle.Fill;
        BackColor = Theme.Content;
        Font = Theme.Body;

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(36, 28, 36, 20) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(Theme.TitleLabel("Near duplicates"));
        _intro = Theme.MutedLabel("");
        _intro.Margin = new Padding(0, 0, 0, 18);
        root.Controls.Add(_intro);

        BuildSetup();
        BuildRunning();
        BuildResults();
        var body = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        _setup.Dock = DockStyle.Top;
        _setupScroll.Controls.Add(_setup);
        _running.Dock = DockStyle.Top;
        body.Controls.Add(_results);
        body.Controls.Add(_running);
        body.Controls.Add(_setupScroll);
        root.Controls.Add(body);
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        root.Controls.Add(Theme.Line(Theme.Border));
        _buttons = [_cancel, _newSearch, _checkAll, _uncheckAll, _keep, _move, _find];
        var footer = new TableLayoutPanel { ColumnCount = _buttons.Length + 1, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 0) };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.Controls.Add(_status, 0, 0);
        for (int i = 0; i < _buttons.Length; i++)
        {
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _buttons[i].Anchor = AnchorStyles.Right;
            _buttons[i].Margin = new Padding(8, 3, 0, 3);
            footer.Controls.Add(_buttons[i], i + 1, 0);
        }

        root.Controls.Add(footer);
        Controls.Add(root);

        ApplySettings();
        _folder.Text = settings.NearDuplicateFolder.Length > 0 ? settings.NearDuplicateFolder : settings.LibraryPath;

        _browse.Click += (_, _) => Browse();
        foreach (RadioButton choice in new[] { _pictures, _videos, _both })
        {
            choice.CheckedChanged += (_, _) =>
            {
                if (choice.Checked)
                {
                    Store(() => _settings.NearDuplicateMedia = SelectedMedia);
                    ShowFfmpegWarning();
                }
            };
        }

        foreach ((CheckBox box, Action<bool> set) in new (CheckBox, Action<bool>)[]
        {
            (_lesser, v => _settings.FindLesserCopies = v), (_exact, v => _settings.FindExactCopies = v),
            (_memes, v => _settings.FindMemes = v), (_doubtful, v => _settings.FindDoubtful = v),
        })
        {
            box.CheckedChanged += (_, _) =>
            {
                Store(() => set(box.Checked));
                ShowKinds();
            };
        }

        foreach ((FindKind kind, CountTile tile) in _tiles)
        {
            tile.Show.LinkClicked += (_, _) => ShowKind(kind);
        }

        _files.TicksChanged += (_, _) => UpdateChecked();
        _files.SelectionChanged += (_, _) => UpdateKeep();
        _keep.Click += (_, _) => KeepSelected();
        _showKept.LinkClicked += (_, _) => ShowKeptAgain();
        _distance.ValueChanged += (_, _) => Store(() => _settings.NearDuplicateMaxDistance = (int)_distance.Value);
        _difference.ValueChanged += (_, _) => Store(() => _settings.NearDuplicateMinDifferencePercent = (int)_difference.Value);
        _resetMatching.LinkClicked += (_, _) =>
        {
            var defaults = new AppSettings();
            _settings.NearDuplicateMaxDistance = defaults.NearDuplicateMaxDistance;
            _settings.NearDuplicateMinDifferencePercent = defaults.NearDuplicateMinDifferencePercent;
            _save();
            ApplySettings();
        };
        _find.Click += async (_, _) => await FindAsync();
        _cancel.Click += (_, _) => Cancel();
        _newSearch.Click += (_, _) => ShowSetup();
        _checkAll.Click += (_, _) => SetShownChecked(true);
        _uncheckAll.Click += (_, _) => SetShownChecked(false);
        _move.Click += async (_, _) => await (_kind == FindKind.LesserCopies ? MoveCheckedAsync() : MoveFoundAsync());
        _showAll.LinkClicked += (_, _) => Filter(null);
        _showPictures.LinkClicked += (_, _) => Filter(false);
        _showVideos.LinkClicked += (_, _) => Filter(true);
        _openPictureReport.LinkClicked += (_, _) => OpenReport(_openPictureReport);
        _openVideoReport.LinkClicked += (_, _) => OpenReport(_openVideoReport);
        _openSimilar.LinkClicked += (_, _) => OpenWithShell(Path.Combine(_root, LibrarySearch.FolderOf(_kind)));
        _openLog.LinkClicked += (_, _) => OpenWithShell(Path.Combine(_root, MoveLogName));
        VisibleChanged += async (_, _) =>
        {
            if (Visible)
            {
                ApplySettings();
                UpdateAcceptButton();
                await CheckFfmpegAsync();
            }
        };
        Theme.Changed += OnThemeChanged;
        Disposed += (_, _) =>
        {
            Theme.Changed -= OnThemeChanged;
            _thumbnails?.Dispose();
        };
        ShowSetup();
    }

    /// <summary>True while searching or moving; the main window does not close then.</summary>
    public bool IsBusy => _cancellation is not null || _moving;

    public void FocusFind()
    {
        if (_setupScroll.Visible)
        {
            _folder.Focus();
        }
    }

    public bool ReadAgain() => false;

    public bool CancelRunning()
    {
        if (_cancellation is null || !_cancel.Enabled)
        {
            return false; // a move is never stopped halfway from the keyboard
        }

        Cancel();
        return true;
    }

    /// <summary>The button Enter presses: only "Search". Moving files always needs a click.</summary>
    public Button? RunButton => !IsBusy && _setupScroll.Visible ? _find : null;

    private NearDuplicateMedia SelectedMedia =>
        _videos.Checked ? NearDuplicateMedia.Videos : _both.Checked ? NearDuplicateMedia.Both : NearDuplicateMedia.Pictures;

    /// <summary>What is ticked to look for.</summary>
    private HashSet<FindKind> SelectedKinds =>
    [
        .. new[] { (_lesser, FindKind.LesserCopies), (_exact, FindKind.ExactCopies), (_memes, FindKind.Memes), (_doubtful, FindKind.Doubtful) }
            .Where(k => k.Item1.Checked).Select(k => k.Item2),
    ];

    private string MoveLogName => _kind == FindKind.LesserCopies ? SimilarFinder.LogFileName : SetAside.LogFileName;

    /// <summary>What only counts for some of the kinds, and no search without any.</summary>
    private void ShowKinds()
    {
        _matching.Visible = _lesser.Checked;
        _find.Enabled = SelectedKinds.Count > 0;
        ShowFfmpegWarning();
    }

    /// <summary>Shows the stored options, which may have changed in Settings.</summary>
    public void ApplySettings()
    {
        if (IsBusy)
        {
            return;
        }

        _loading = true;
        _lesser.Checked = _settings.FindLesserCopies;
        _exact.Checked = _settings.FindExactCopies;
        _memes.Checked = _settings.FindMemes;
        _doubtful.Checked = _settings.FindDoubtful;
        _distance.Value = _settings.NearDuplicateMaxDistance;
        _difference.Value = _settings.NearDuplicateMinDifferencePercent;
        (_settings.NearDuplicateMedia switch
        {
            NearDuplicateMedia.Videos => _videos,
            NearDuplicateMedia.Both => _both,
            _ => _pictures,
        }).Checked = true;
        string text = _folder.Text;
        _folder.Items.Clear();
        _folder.Items.AddRange([.. new[] { _settings.LibraryPath, _settings.NearDuplicateFolder }
            .Concat(_settings.RecentFolders)
            .Where(f => f.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)]);
        _folder.Text = text;
        _loading = false;
        ShowKinds();
    }

    private void BuildSetup()
    {
        var folderCard = new Card();
        folderCard.AddRow(new Label { Text = "Folder to search", Font = Theme.Strong, AutoSize = true, Margin = new Padding(0, 0, 0, 6) });
        var folderRow = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = Padding.Empty };
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        folderRow.Controls.Add(_folder, 0, 0);
        folderRow.Controls.Add(_browse, 1, 0);
        folderCard.AddRow(folderRow);
        folderCard.AddRow(Theme.MutedLabel(
            "Its subfolders are searched too, except those starting with _. Files in reviewed day folders " +
            "(a description after the date) are listed unticked.", Theme.Small));
        _setup.Controls.Add(folderCard);

        var kinds = new Card();
        kinds.AddRow(new Label { Text = "Look for", Font = Theme.Strong, AutoSize = true, Margin = new Padding(0, 0, 0, 2) });
        kinds.AddRow(SortView.OptionRow(_lesser, "Smaller versions of the same photo or video, such as WhatsApp's", SimilarFinder.SimilarFolder));
        kinds.AddRow(Theme.Line(Theme.Separator));
        kinds.AddRow(SortView.OptionRow(_exact, "The same file twice, byte for byte", MediaOrganizer.DuplicatesFolder));
        kinds.AddRow(Theme.Line(Theme.Separator));
        kinds.AddRow(SortView.OptionRow(_memes, "Pictures full of text and WhatsApp's own promotions", MediaOrganizer.ClassifiedFolder));
        kinds.AddRow(Theme.Line(Theme.Separator));
        kinds.AddRow(SortView.OptionRow(_doubtful, "Pictures and WhatsApp videos with some text, screenshots, stickers", MediaOrganizer.ReviewFolder));
        kinds.AddRow(Theme.MutedLabel(
            "The first search for memes or doubtful files can take hours in a big library. What was read is remembered, so the next ones only " +
            "read new files.", Theme.Small));
        _setup.Controls.Add(kinds);

        var mediaCard = new Card();
        mediaCard.AddRow(new Label { Text = "Look at", Font = Theme.Strong, AutoSize = true, Margin = new Padding(0, 0, 0, 2) });
        var choices = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        choices.Controls.AddRange([_pictures, _videos, _both]);
        mediaCard.AddRow(choices);
        mediaCard.AddRow(Theme.MutedLabel(
            "Pictures: .jpg, .png, .heic and .webp. Videos need ffmpeg and take longer: three frames of each are compared.", Theme.Small));
        mediaCard.AddRow(_ffmpegWarning);
        _setup.Controls.Add(mediaCard);

        _matching.AddRow(new Label { Text = "How close a lesser copy must be", Font = Theme.Strong, AutoSize = true, Margin = new Padding(0, 0, 0, 4) });
        _matching.AddRow(NumberRow("Max. hash distance (0-20; higher finds more, and more mistakes)", _distance));
        _matching.AddRow(NumberRow("Min. difference in size or dimensions (%)", _difference));
        _matching.AddRow(Theme.MutedLabel(
            "A copy looks the same but is smaller, such as the WhatsApp version of a camera photo, even turned or mirrored. " +
            "Shots of one burst and nearly plain pictures (black, blank) are never copies.", Theme.Small));
        _matching.AddRow(_resetMatching);
        _setup.Controls.Add(_matching);
    }

    private void BuildRunning()
    {
        var card = new Card();
        var heading = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = Padding.Empty };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        heading.Controls.Add(_progressTitle, 0, 0);
        heading.Controls.Add(_timeLeft, 1, 0);
        card.AddRow(heading);
        card.AddRow(_bar);
        card.AddRow(_progressDetail);
        _running.Controls.Add(card);
    }

    private void BuildResults()
    {
        _results.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _results.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _results.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _results.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var summary = new Card();
        summary.AddRow(_resultTitle);
        summary.AddRow(_resultNotes);
        _resultLinks.Controls.AddRange([_showLabel, _showAll, _showPictures, _showVideos, _openPictureReport, _openVideoReport, _openSimilar, _openLog, _showKept]);
        summary.AddRow(_resultLinks);
        _results.Controls.Add(summary, 0, 0);

        _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = MoveColumn, HeaderText = "Move copy" });
        _grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = MoveBothColumn, HeaderText = "Move both" });
        _grid.Columns.Add(new DataGridViewImageColumn { Name = KeptColumn, HeaderText = "Kept", ImageLayout = DataGridViewImageCellLayout.Zoom, ReadOnly = true });
        _grid.Columns.Add(new DataGridViewImageColumn { Name = CopyColumn, HeaderText = "Lesser copy", ImageLayout = DataGridViewImageCellLayout.Zoom, ReadOnly = true });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = DetailsColumn,
            HeaderText = "Details (right-click a picture for more)",
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            ReadOnly = true,
            DefaultCellStyle = new DataGridViewCellStyle
            {
                WrapMode = DataGridViewTriState.True,
                Alignment = DataGridViewContentAlignment.MiddleLeft,
                Padding = new Padding(8, 0, 0, 0),
            },
        });
        _grid.ColumnHeadersDefaultCellStyle.Font = Theme.Strong;
        Theme.StyleGrid(_grid);
        _grid.CellFormatting += OnCellFormatting;
        _grid.CellDoubleClick += OnCellDoubleClick;
        _grid.CellMouseDown += OnCellMouseDown;
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty)
            {
                _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            }
        };
        _grid.CellValueChanged += (_, e) =>
        {
            if (e.RowIndex >= 0)
            {
                // The kept file only goes together with its copy.
                DataGridViewRow row = _grid.Rows[e.RowIndex];
                string column = _grid.Columns[e.ColumnIndex].Name;
                if (column == MoveBothColumn && row.Cells[MoveBothColumn].Value is true)
                {
                    row.Cells[MoveColumn].Value = true;
                }
                else if (column == MoveColumn && row.Cells[MoveColumn].Value is not true && row.Cells[MoveBothColumn].Value is true)
                {
                    row.Cells[MoveBothColumn].Value = false;
                }
            }

            if (!_bulk)
            {
                UpdateChecked();
            }
        };
        _grid.KeyDown += (_, e) =>
        {
            if (e.KeyData == Keys.Space)
            {
                ToggleSelected(MoveColumn);
                e.Handled = true;
            }
        };
        // The box itself ticks when Space is released: handled too, or it would undo the change.
        _grid.KeyUp += (_, e) => e.Handled |= e.KeyData == Keys.Space;
        // Both lists in one place; the kind shown says which one is visible.
        var lists = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        lists.Controls.Add(_grid);
        lists.Controls.Add(_files);
        _listCard.AddRow(lists);
        _listCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        foreach (FindKind kind in _tiles.Keys.Order())
        {
            Card card = _tiles[kind].Card;
            card.Margin = new Padding(0, 0, 12, 12);
            card.Dock = DockStyle.Fill; // same height for all
            _tilesRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            _tilesRow.Controls.Add(card, _tilesRow.ColumnStyles.Count - 1, 0);
        }

        _results.Controls.Add(_tilesRow, 0, 1);
        _results.Controls.Add(_listCard, 0, 2);
    }

    private static TableLayoutPanel Stack()
    {
        var stack = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Margin = Padding.Empty };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return stack;
    }

    private static RadioButton MediaChoice(string text) =>
        new() { Text = text, AutoSize = true, Margin = new Padding(0, 4, 24, 4) };

    private static LinkLabel ResultLink(string text) =>
        new() { Text = text, AutoSize = true, Margin = new Padding(0, 2, 18, 2) };

    private static NumericUpDown Number(int minimum, int maximum) =>
        new() { Minimum = minimum, Maximum = maximum, Width = 70, Anchor = AnchorStyles.Right, TextAlign = HorizontalAlignment.Right };

    private static TableLayoutPanel NumberRow(string text, NumericUpDown number)
    {
        var row = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = new Padding(0, 2, 0, 2) };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.Controls.Add(new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        row.Controls.Add(number, 1, 0);
        return row;
    }

    private void Store(Action change)
    {
        if (_loading)
        {
            return;
        }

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

    /// <summary>Looks for ffmpeg once, off the UI thread (it starts two processes).</summary>
    private async Task CheckFfmpegAsync()
    {
        if (_ffmpegFound is null)
        {
            _ffmpegFound = await Task.Run(NearDuplicateSearch.VideoToolAvailable);
            ShowFfmpegWarning();
        }
    }

    private void ShowFfmpegWarning()
    {
        _ffmpegWarning.Text = "ffmpeg was not found, so videos would be skipped (exact copies are still found). Settings shows whether it is installed now.";
        _ffmpegWarning.Visible = _ffmpegFound == false && NearDuplicateSearch.IncludesVideos(SelectedMedia) &&
            (_lesser.Checked || _memes.Checked || _doubtful.Checked);
    }

    private void ShowButtons(params Button[] shown)
    {
        foreach (Button button in _buttons)
        {
            button.Visible = shown.Contains(button);
        }
    }

    private void ShowSetup()
    {
        _intro.Text = "Copies, memes and doubtful files in folders that are already sorted. " +
                      "Nothing moves until you have looked at them.";
        _setupScroll.Visible = true;
        _running.Visible = false;
        _results.Visible = false;
        _grid.Rows.Clear();
        _found = [];
        _files.Start([], null);
        _thumbnails?.Clear();
        ShowButtons(_find);
        _status.Text = "The files you choose are moved to their side folder, never deleted.";
        ApplySettings();
        UpdateAcceptButton();
    }

    private void ShowRunning(string folder, NearDuplicateMedia media)
    {
        _intro.Text = $"Searching {folder}. The other sections can be used meanwhile.";
        _setupScroll.Visible = false;
        _results.Visible = false;
        _running.Visible = true;
        _progressTitle.Text = "Starting...";
        _timeLeft.Text = "";
        _progressDetail.Text = media == NearDuplicateMedia.Both ? "Pictures first, then videos." : "";
        _bar.Indeterminate = true;
        _stage = null;
        ShowButtons(_cancel);
        _cancel.Enabled = true;
        _status.Text = "The PC stays awake until this ends (the screen may turn off). What was read is remembered, so the next search is much faster.";
        UpdateAcceptButton();
    }

    private void ShowProgress(ScanProgress p)
    {
        if (p.Stage != _stage)
        {
            _stage = p.Stage;
            _stageClock = Stopwatch.StartNew();
            _timeLeft.Text = "";
        }

        bool counting = p.Total > 0;
        _bar.Indeterminate = !counting;
        if (counting)
        {
            _gate.Report((double)p.Done / p.Total);
            _bar.Maximum = p.Total;
            _bar.Value = p.Done;
            _timeLeft.Text = p.Remaining(_stageClock!.Elapsed) is { } left
                ? ProgressEstimate.DescribeRemaining(left)
                : "";
        }
        else
        {
            _timeLeft.Text = "";
        }

        _progressTitle.Text = LibrarySearch.StageText(p);
        if (p.Stage == ScanStage.ReadingContent)
        {
            _progressDetail.Text = "You can cancel at any time: what was found until then is shown, and the next search goes on from there.";
        }
    }

    private async Task FindAsync()
    {
        using IDisposable? turn = _gate.TryStart("A near-duplicate search", "Near duplicates");
        if (turn is null)
        {
            MessageBox.Show(FindForm(), _gate.BusyMessage, Product, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        string folder = _folder.Text.Trim();
        if (folder.Length == 0 || !Directory.Exists(folder))
        {
            MessageBox.Show(FindForm(), "Please select a valid folder first.", Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _root = Path.GetFullPath(folder);
        _searched = SelectedMedia;
        _searchedKinds = SelectedKinds;
        _settings.NearDuplicateFolder = folder;
        _save();
        var request = new NearDuplicateRequest(_root, _searched, (int)_distance.Value, (double)_difference.Value / 100);
        var progress = new Progress<ScanProgress>(ShowProgress);
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        ShowRunning(_root, _searched);
        var clock = Stopwatch.StartNew();
        try
        {
            var search = new LibrarySearchRequest(request, _searchedKinds);
            LibrarySearchResult result = await Task.Run(() => LibrarySearch.RunAsync(search, progress, cancellation.Token));

            await Task.Yield(); // let the last progress report paint first
            _cancellation = null;
            if (result.Lesser.VideosSkipped || result.VideosNotChecked)
            {
                _ffmpegFound = false;
            }

            ShowResults(result, clock.Elapsed);
        }
        catch (OperationCanceledException)
        {
            _cancellation = null;
            ShowSetup();
            _status.Text = "Search cancelled. What was read so far is remembered.";
        }
        catch (Exception ex)
        {
            _cancellation = null;
            _gate.ReportFailure();
            ShowSetup();
            MessageBox.Show(FindForm(), ex.Message, Product, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _cancellation = null;
            UpdateAcceptButton();
        }
    }

    private void Cancel()
    {
        _cancellation?.Cancel();
        _cancel.Enabled = false;
        _status.Text = "Stopping...";
    }

    private void ShowResults(LibrarySearchResult found, TimeSpan elapsed)
    {
        NearDuplicateResult result = found.Lesser;
        _running.Visible = false;
        _setupScroll.Visible = false;
        _results.Visible = true;
        string title = $"{LibrarySearch.Describe(found, _searched)}, in {ProgressEstimate.Duration(elapsed)}";
        _resultTitle.Text = char.ToUpperInvariant(title[0]) + title[1..];
        List<string> notes = LibrarySearch.Notes(found);
        _resultNotes.Text = string.Join(Environment.NewLine, notes);
        _resultNotes.Visible = notes.Count > 0;

        _thumbnails ??= CreateThumbnails();
        _thumbnails.Clear();
        int thumb = LogicalToDeviceUnits(ThumbLogical);
        _grid.Columns[MoveColumn]!.Width = LogicalToDeviceUnits(88);
        _grid.Columns[MoveBothColumn]!.Width = LogicalToDeviceUnits(88);
        _grid.Columns[KeptColumn]!.Width = _grid.Columns[CopyColumn]!.Width = thumb + LogicalToDeviceUnits(12);
        _grid.RowTemplate.Height = thumb + LogicalToDeviceUnits(12);
        _found = [.. found.Found];
        _keptCount = found.Kept;
        _files.Start(_found, _thumbnails);
        _bulk = true; // ShowKind counts them below
        _grid.Rows.Clear();
        foreach (SimilarCandidate c in result.Candidates)
        {
            DataGridViewRow row = _grid.Rows[_grid.Rows.Add()];
            row.Tag = c; // before the boxes: ticking one reads it
            row.Cells[MoveColumn].Value = !c.IsReviewedCopy; // a reviewed folder's file only moves when the person ticks it

            if (c.IsReviewedCopy || SimilarityRules.IsInReviewedFolder(c.KeeperPath))
            {
                // A text of its own: the column's empty value is an unticked box, which a text cell cannot show.
                row.Cells[MoveBothColumn] = new DataGridViewTextBoxCell
                {
                    ValueType = typeof(string),
                    Value = "—",
                    Style = { Alignment = DataGridViewContentAlignment.MiddleCenter, NullValue = "" },
                };
                row.Cells[MoveBothColumn].ReadOnly = true; // only once it is in a row
            }
            else
            {
                row.Cells[MoveBothColumn].Value = false;
            }

            row.Cells[DetailsColumn].Value = Describe(c);
        }

        _bulk = false;
        bool mixed = result.PictureCopies > 0 && result.VideoCopies > 0;
        _showAll.Text = $"All ({result.Candidates.Count})";
        _showPictures.Text = $"Pictures ({result.PictureCopies})";
        _showVideos.Text = $"Videos ({result.VideoCopies})";
        _mixed = mixed;
        // One link per list, named after what it lists: a single "report" link opened both files.
        ShowReportLink(_openPictureReport, result.Reports.FirstOrDefault(r => !NearDuplicateSearch.IsVideoReport(r)));
        ShowReportLink(_openVideoReport, result.Reports.FirstOrDefault(NearDuplicateSearch.IsVideoReport));
        Filter(null);
        ShowTiles();
        ShowKind(_searchedKinds.Order().FirstOrDefault(k => CountOf(k) > 0, _searchedKinds.Min()));
        UpdateAcceptButton();
    }

    private int CountOf(FindKind kind) => kind == FindKind.LesserCopies ? _grid.Rows.Count : _found.Count(f => f.Kind == kind);

    /// <summary>
    /// A tile for each kind that was looked for, when there were several. The others are hidden, not taken out: a change of look
    /// only recolours what is in the window.
    /// </summary>
    private void ShowTiles()
    {
        FindKind[] all = [.. _tiles.Keys.Order()];
        _tilesRow.SuspendLayout();
        for (int i = 0; i < all.Length; i++)
        {
            bool shown = _searchedKinds.Contains(all[i]);
            _tiles[all[i]].Card.Visible = shown;
            _tilesRow.ColumnStyles[i] = shown ? new ColumnStyle(SizeType.Percent, 100f / _searchedKinds.Count) : new ColumnStyle(SizeType.Absolute, 0);
        }

        _tilesRow.ResumeLayout();
        _tilesRow.Visible = _searchedKinds.Count > 1;
    }

    /// <summary>Shows the list of one kind, with the buttons and links that belong to it.</summary>
    private void ShowKind(FindKind kind)
    {
        _kind = kind;
        bool lesser = kind == FindKind.LesserCopies;
        foreach ((FindKind k, CountTile tile) in _tiles)
        {
            tile.Set(CountOf(k), $"to {LibrarySearch.FolderOf(k)}");
            tile.Show.Enabled = k != kind;
            tile.Show.Text = k == kind ? "Shown below" : "Show these";
        }

        int count = CountOf(kind);
        _intro.Text = $"Searched {_root}." + (count == 0 ? "" : kind switch
        {
            FindKind.LesserCopies => " Untick the copies you want to keep where they are, then move the rest. " +
                "Tick Move both where neither file is worth keeping there. Keys: Space for Move copy, Enter for Move both.",
            FindKind.ExactCopies => " The kept file stays where it is. Untick the copies you want to keep too, then move the rest. Space ticks the selected rows.",
            _ => " Tick the files you do not want in the library, then move them. There can be invitations and photos of signs among them. " +
                "Space ticks the selected rows.",
        });
        _grid.Visible = lesser;
        _files.Visible = !lesser;
        if (!lesser)
        {
            _files.ShowKind(kind, _found.Where(f => f.Kind == kind), _root);
        }

        _showLabel.Visible = _showAll.Visible = _showPictures.Visible = _showVideos.Visible = lesser && _mixed;
        _openPictureReport.Visible = lesser && _openPictureReport.Tag is not null;
        _openVideoReport.Visible = lesser && _openVideoReport.Tag is not null;
        _openSimilar.Text = $"Open {LibrarySearch.FolderOf(kind)}";
        _openSimilar.Visible = Directory.Exists(Path.Combine(_root, LibrarySearch.FolderOf(kind)));
        _openLog.Visible = File.Exists(Path.Combine(_root, MoveLogName));
        _showKept.Visible = _keptCount > 0 && kind is FindKind.Memes or FindKind.Doubtful;
        _resultLinks.Visible = true;
        _listCard.Visible = count > 0;
        bool canKeep = kind is FindKind.Memes or FindKind.Doubtful;
        ShowButtons(count == 0 ? [_newSearch] : canKeep ? [_newSearch, _checkAll, _uncheckAll, _keep, _move] : [_newSearch, _checkAll, _uncheckAll, _move]);
        UpdateKeep();
        UpdateChecked();
        PreloadThumbnails();
    }

    /// <summary>Loads the pictures of the rows further down too, so that they are there when scrolling.</summary>
    private void PreloadThumbnails()
    {
        IEnumerable<(string, bool)> lesser = _grid.Rows.Cast<DataGridViewRow>().Select(r => r.Tag).OfType<SimilarCandidate>()
            .SelectMany(c => new[] { (c.KeeperPath, c.IsVideo), (c.CopyPath, c.IsVideo) });
        IEnumerable<(string, bool)> found = _files.Files
            .SelectMany(f => f.Kept is { } kept ? new[] { (kept.Path, f.IsVideo), (f.Path, f.IsVideo) } : [(f.Path, f.IsVideo)]);
        _thumbnails?.Preload(_kind == FindKind.LesserCopies ? lesser : found);
    }

    /// <summary>The waiting pictures are drawn in the colours of the look: draw them again.</summary>
    private void OnThemeChanged(object? sender, EventArgs e)
    {
        _thumbnails?.RefreshPlaceholders();
        _grid.Invalidate();
        _files.Invalidate();
    }

    private ThumbnailLoader CreateThumbnails()
    {
        var loader = new ThumbnailLoader(LogicalToDeviceUnits(ThumbLogical), () => _gate.Running is not null);
        _gate.Ended += (_, _) => loader.Continue();
        loader.Loaded += (_, _) =>
        {
            _grid.Invalidate();
            _files.Invalidate();
        };
        return loader;
    }

    private string Describe(SimilarCandidate c) => string.Join(Environment.NewLine,
        $"Kept:  {Relative(c.KeeperPath)}",
        $"       {c.KeeperWidth}x{c.KeeperHeight}, {Wording.FileSize(c.KeeperSize)}" +
        (SimilarityRules.IsInReviewedFolder(c.KeeperPath) ? ", always kept (reviewed day folder)" : ""),
        $"Copy:  {Relative(c.CopyPath)}",
        $"       {c.CopyWidth}x{c.CopyHeight}, {Wording.FileSize(c.CopySize)}" +
        (c.IsReviewedCopy ? ", in a reviewed day folder" : ""),
        $"Difference: {c.Distance} of 64" + (c.IsVideo ? " (worst of 3 frames)" : ""));

    private string Relative(string path) => Path.GetRelativePath(_root, path);

    /// <summary>Shows all the rows, or only the pictures or the videos.</summary>
    private void Filter(bool? videos)
    {
        _grid.CurrentCell = null; // a hidden row cannot hold the current cell
        _grid.ClearSelection(); // nor be ticked from the keyboard without being seen
        foreach (DataGridViewRow row in _grid.Rows)
        {
            row.Visible = videos is null || ((SimilarCandidate)row.Tag!).IsVideo == videos;
        }

        _showAll.LinkVisited = videos is null;
        _showPictures.LinkVisited = videos == false;
        _showVideos.LinkVisited = videos == true;
    }

    private void OnCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || _thumbnails is null || _grid.Rows[e.RowIndex].Tag is not SimilarCandidate c)
        {
            return;
        }

        string column = _grid.Columns[e.ColumnIndex].Name;
        if (column is KeptColumn or CopyColumn)
        {
            // Asked for only when the row is shown, so a long list opens at once.
            e.Value = _thumbnails.Get(column == KeptColumn ? c.KeeperPath : c.CopyPath, c.IsVideo);
            e.FormattingApplied = true;
        }
    }

    private void OnCellDoubleClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || _grid.Rows[e.RowIndex].Tag is not SimilarCandidate c)
        {
            return;
        }

        string column = _grid.Columns[e.ColumnIndex].Name;
        string? path = column == KeptColumn ? c.KeeperPath : column == CopyColumn ? c.CopyPath : null;
        if (path is not null && File.Exists(path))
        {
            OpenWithShell(path);
        }
    }

    /// <summary>Right-click on a picture: open it, show it in its folder, copy its path.</summary>
    private void OnCellMouseDown(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (e.Button != MouseButtons.Right || e.RowIndex < 0 || e.ColumnIndex < 0 || _grid.Rows[e.RowIndex].Tag is not SimilarCandidate c)
        {
            return;
        }

        string column = _grid.Columns[e.ColumnIndex].Name;
        string? path = column == KeptColumn ? c.KeeperPath : column == CopyColumn ? c.CopyPath : null;
        if (path is null)
        {
            return;
        }

        FileMenu.Fill(_pictureMenu, path);
        _pictureMenu.Show(Cursor.Position);
    }

    private void SetShownChecked(bool value)
    {
        if (_kind != FindKind.LesserCopies)
        {
            _files.TickAll(value);
            return;
        }

        SetBoxes(_grid.Rows.Cast<DataGridViewRow>().Where(r => r.Visible && !(value && ((SimilarCandidate)r.Tag!).IsReviewedCopy)), MoveColumn, value);
    }

    /// <summary>
    /// Enter in the list ticks "Move both". Taken here because the list keeps Enter to itself (it goes to the next row),
    /// without a KeyDown, once a box was clicked. No button answers to Enter while the list is shown.
    /// </summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Enter && _grid.ContainsFocus)
        {
            ToggleSelected(MoveBothColumn);
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>Space ("Move copy") and Enter ("Move both"): ticks the selected rows, or unticks them when all are ticked.</summary>
    private void ToggleSelected(string column)
    {
        List<DataGridViewRow> rows = [.. _grid.SelectedRows.Cast<DataGridViewRow>().Where(r => r.Visible && !r.Cells[column].ReadOnly)];
        _grid.EndEdit(); // a box being edited would keep showing its old value
        SetBoxes(rows, column, !rows.All(r => r.Cells[column].Value is true));
    }

    /// <summary>Sets a box in many rows and counts once: counting after every box froze the window with a long list.</summary>
    private void SetBoxes(IEnumerable<DataGridViewRow> rows, string column, bool value)
    {
        _bulk = true;
        try
        {
            foreach (DataGridViewRow row in rows)
            {
                row.Cells[column].Value = value;
            }
        }
        finally
        {
            _bulk = false;
        }

        UpdateChecked();
    }

    private List<DataGridViewRow> CheckedRows() =>
        [.. _grid.Rows.Cast<DataGridViewRow>().Where(r => r.Cells[MoveColumn].Value is true)];

    private void UpdateChecked()
    {
        if (_kind != FindKind.LesserCopies)
        {
            int ticked = _files.Ticked.Count;
            _move.Text = LibrarySearch.MoveButtonText(_kind, ticked);
            _move.Enabled = ticked > 0 && !_moving;
            if (!_moving && _files.Rows.Count > 0)
            {
                _status.Text = $"{ticked} of {_files.Rows.Count} ticked. Unticked files stay where they are.";
            }

            return;
        }

        List<SimilarCandidate> asked = [.. CheckedRows().Select(Asked)];
        int count = asked.Count;
        _move.Text = NearDuplicateSearch.MoveButtonText(asked);
        _move.Enabled = count > 0 && !_moving;
        if (!_moving && _grid.Rows.Count > 0)
        {
            _status.Text = $"{count} of {_grid.Rows.Count} ticked. Unticked files stay where they are.";
        }
    }

    /// <summary>What a row asks for: its copy, and the kept file when that is ticked too.</summary>
    private static SimilarCandidate Asked(DataGridViewRow row) =>
        (SimilarCandidate)row.Tag! with
        {
            MoveKeeper = row.Cells[MoveBothColumn].Value is true,
            MoveReviewed = row.Cells[MoveColumn].Value is true,
        };

    private async Task MoveCheckedAsync()
    {
        List<DataGridViewRow> rows = CheckedRows();
        if (rows.Count == 0)
        {
            return;
        }

        using IDisposable? turn = _gate.TryStart("Moving near duplicates", "Near duplicates");
        if (turn is null)
        {
            MessageBox.Show(FindForm(), _gate.BusyMessage, Product, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        List<SimilarCandidate> candidates = [.. rows.Select(Asked)];
        string question = NearDuplicateSearch.MoveQuestion(_root, candidates, _grid.Rows.Cast<DataGridViewRow>().Select(Asked));
        if (MessageBox.Show(FindForm(), question,
                Product, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
        {
            return;
        }

        List<SimilarCandidate> movedFiles = []; // filled by the background move, read only after it finished
        var progress = MoveProgress(candidates.Count);
        SetMoving(true);
        try
        {
            // Off the UI thread, so the window keeps painting while hundreds of files move.
            string root = _root;
            await (_thumbnails?.PauseAsync() ?? Task.CompletedTask); // a file being read cannot be moved
            (int moved, int failed) = await Task.Run(() => SimilarFinder.MoveCopies(root, candidates, progress, movedFiles: movedFiles));
            (_resultTitle.Text, _resultNotes.Text) = NearDuplicateSearch.DescribeMove(moved, failed);
            _resultNotes.Visible = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(FindForm(), ex.Message, Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            AfterMove(movedFiles.Select(m => m.CopyPath));
        }
    }

    /// <summary>Moves the ticked files of the kind shown (not lesser copies) to its folder.</summary>
    private async Task MoveFoundAsync()
    {
        FindKind kind = _kind;
        List<FoundFile> files = _files.Ticked;
        if (files.Count == 0)
        {
            return;
        }

        using IDisposable? turn = _gate.TryStart("Moving files", "Near duplicates");
        if (turn is null)
        {
            MessageBox.Show(FindForm(), _gate.BusyMessage, Product, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (MessageBox.Show(FindForm(), LibrarySearch.MoveQuestion(_root, kind, files.Count),
                Product, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
        {
            return;
        }

        List<FoundFile> movedFiles = []; // filled by the background move, read only after it finished
        var progress = MoveProgress(files.Count);
        SetMoving(true);
        try
        {
            string root = _root;
            await (_thumbnails?.PauseAsync() ?? Task.CompletedTask); // a file being read cannot be moved
            (int moved, int failed) = await Task.Run(() => SetAside.Move(root, files, progress, movedFiles));
            (_resultTitle.Text, _resultNotes.Text) = LibrarySearch.DescribeMove(kind, moved, failed);
            _resultNotes.Visible = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(FindForm(), ex.Message, Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            AfterMove(movedFiles.Select(m => m.Path));
        }
    }

    private void UpdateKeep() => _keep.Enabled = _files.SelectedRows.Count > 0 && !_moving;

    /// <summary>Keeps the selected files where they are and stops showing them in searches of this folder.</summary>
    private void KeepSelected()
    {
        List<FoundFile> files = _files.Selected;
        if (files.Count == 0)
        {
            return;
        }

        if (!KeptFiles.Add(_root, files))
        {
            MessageBox.Show(FindForm(), $"The list of files to keep ({KeptFiles.FileName}) could not be saved in {_root}, so nothing was hidden.",
                Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var hidden = files.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _found.RemoveAll(f => hidden.Contains(f.Path));
        _keptCount += files.Count;
        ShowKind(_kind);
        _status.Text = $"{Wording.Plural(files.Count, "file")} kept where {(files.Count == 1 ? "it is" : "they are")}. " +
            "They will not show up in the next searches of this folder.";
    }

    private void ShowKeptAgain()
    {
        if (!KeptFiles.Clear(_root))
        {
            MessageBox.Show(FindForm(), $"The list of files to keep ({KeptFiles.FileName}) could not be emptied in {_root}.",
                Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _keptCount = 0;
        _showKept.Visible = false;
        _status.Text = "They will be in the next search.";
    }

    /// <summary>
    /// The lists after some files moved: without them, and without the other copies of a kept file that moved, which have nothing
    /// left to be compared with. A file can be in more than one list.
    /// </summary>
    private void AfterMove(IEnumerable<string> movedPaths)
    {
        var moved = movedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (DataGridViewRow row in _grid.Rows.Cast<DataGridViewRow>().ToList())
        {
            if (row.Tag is SimilarCandidate c && (moved.Contains(c.CopyPath) || moved.Contains(c.KeeperPath)))
            {
                _grid.Rows.Remove(row);
            }
        }

        _found.RemoveAll(f => moved.Contains(f.Path) || (f.Kept is { } kept && moved.Contains(kept.Path)));
        SetMoving(false);
        if (_kind == FindKind.LesserCopies)
        {
            _mixed = false; // the counts of these links are from the search
            Filter(null);
        }

        ShowKind(_kind);
        if (CountOf(_kind) == 0)
        {
            _status.Text = "Nothing left to review here.";
        }

        _thumbnails?.Resume();
    }

    /// <summary>"Moved 120" reports from the move become "Moved 120 of 353, about 2 minutes left", also in the taskbar and menu.</summary>
    private Progress<string> MoveProgress(int total)
    {
        DateTime started = DateTime.UtcNow;
        return new Progress<string>(message =>
        {
            if (!message.StartsWith("Moved ", StringComparison.Ordinal) || !int.TryParse(message.AsSpan(6), out int done))
            {
                _status.Text = message;
                return;
            }

            _gate.Report((double)done / Math.Max(1, total));
            string left = ProgressEstimate.Remaining(done, total, DateTime.UtcNow - started) is { } r
                ? ", " + ProgressEstimate.DescribeRemaining(r)
                : "";
            _status.Text = $"Moved {done} of {total}{left}";
        });
    }

    private void SetMoving(bool moving)
    {
        _moving = moving;
        Cursor = moving ? Cursors.WaitCursor : Cursors.Default;
        _grid.Enabled = _files.Enabled = _tilesRow.Enabled = _checkAll.Enabled = _uncheckAll.Enabled = _newSearch.Enabled = !moving;
        _move.Enabled = !moving;
        _keep.Enabled = !moving && _files.SelectedRows.Count > 0;
    }

    private static void ShowReportLink(LinkLabel link, string? path)
    {
        link.Visible = path is not null;
        link.Tag = path;
    }

    private void OpenReport(LinkLabel link)
    {
        if (link.Tag is string path && File.Exists(path))
        {
            OpenWithShell(path);
        }
    }

    private void UpdateAcceptButton()
    {
        if (FindForm() is { } form && Visible)
        {
            form.AcceptButton = RunButton;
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
}
