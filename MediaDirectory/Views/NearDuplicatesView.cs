using System.Diagnostics;

namespace MediaDirectory;

/// <summary>
/// The "Near duplicates" section. First a folder, pictures and/or videos and how close a copy must be; while searching,
/// the progress; then every lesser copy next to the file it would be kept for, ticked, so the wrong ones can be unticked
/// before anything moves to <c>_similar</c>. "Move both" moves the file it would be kept for as well.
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
    private readonly Button _find = Theme.PrimaryButton("Find near duplicates");
    private readonly Button _cancel = Theme.SecondaryButton("Cancel");
    private readonly Button _newSearch = Theme.SecondaryButton("New search");
    private readonly Button _checkAll = Theme.SecondaryButton("Check all");
    private readonly Button _uncheckAll = Theme.SecondaryButton("Uncheck all");
    private readonly Button _move = Theme.PrimaryButton("Move");
    private readonly Button[] _buttons;
    private readonly FolderBrowserDialog _dialog = new();

    private ThumbnailLoader? _thumbnails;
    private readonly ContextMenuStrip _pictureMenu = new();
    private CancellationTokenSource? _cancellation;
    private bool _moving;
    private bool _loading;
    private bool? _ffmpegFound;
    private string _root = "";
    private NearDuplicateMedia _searched;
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
        _buttons = [_cancel, _newSearch, _checkAll, _uncheckAll, _move, _find];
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
        _move.Click += async (_, _) => await MoveCheckedAsync();
        _showAll.LinkClicked += (_, _) => Filter(null);
        _showPictures.LinkClicked += (_, _) => Filter(false);
        _showVideos.LinkClicked += (_, _) => Filter(true);
        _openPictureReport.LinkClicked += (_, _) => OpenReport(_openPictureReport);
        _openVideoReport.LinkClicked += (_, _) => OpenReport(_openVideoReport);
        _openSimilar.LinkClicked += (_, _) => OpenWithShell(Path.Combine(_root, SimilarFinder.SimilarFolder));
        _openLog.LinkClicked += (_, _) => OpenWithShell(Path.Combine(_root, SimilarFinder.LogFileName));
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

    /// <summary>The button Enter presses: only "Find near duplicates". Moving files always needs a click.</summary>
    public Button? RunButton => !IsBusy && _setupScroll.Visible ? _find : null;

    private NearDuplicateMedia SelectedMedia =>
        _videos.Checked ? NearDuplicateMedia.Videos : _both.Checked ? NearDuplicateMedia.Both : NearDuplicateMedia.Pictures;

    /// <summary>Shows the stored options, which may have changed in Settings.</summary>
    public void ApplySettings()
    {
        if (IsBusy)
        {
            return;
        }

        _loading = true;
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
        ShowFfmpegWarning();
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
            "(a description after the date) are always kept.", Theme.Small));
        _setup.Controls.Add(folderCard);

        var mediaCard = new Card();
        mediaCard.AddRow(new Label { Text = "Look at", Font = Theme.Strong, AutoSize = true, Margin = new Padding(0, 0, 0, 2) });
        var choices = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        choices.Controls.AddRange([_pictures, _videos, _both]);
        mediaCard.AddRow(choices);
        mediaCard.AddRow(Theme.MutedLabel(
            "Pictures: .jpg, .png, .heic and .webp. Videos need ffmpeg and take longer: three frames of each are compared.", Theme.Small));
        mediaCard.AddRow(_ffmpegWarning);
        _setup.Controls.Add(mediaCard);

        var matching = new Card();
        matching.AddRow(new Label { Text = "How close a copy must be", Font = Theme.Strong, AutoSize = true, Margin = new Padding(0, 0, 0, 4) });
        matching.AddRow(NumberRow("Max. hash distance (0-20; higher finds more, and more mistakes)", _distance));
        matching.AddRow(NumberRow("Min. difference in size or dimensions (%)", _difference));
        matching.AddRow(Theme.MutedLabel(
            "A copy looks the same but is smaller, such as the WhatsApp version of a camera photo, even turned or mirrored. " +
            "Shots of one burst and nearly plain pictures (black, blank) are never copies.", Theme.Small));
        matching.AddRow(_resetMatching);
        _setup.Controls.Add(matching);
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
        _results.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var summary = new Card();
        summary.AddRow(_resultTitle);
        summary.AddRow(_resultNotes);
        _resultLinks.Controls.AddRange([_showLabel, _showAll, _showPictures, _showVideos, _openPictureReport, _openVideoReport, _openSimilar, _openLog]);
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

            UpdateChecked();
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
        _listCard.AddRow(_grid);
        _listCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _results.Controls.Add(_listCard, 0, 1);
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
        _ffmpegWarning.Text = "ffmpeg was not found, so videos would be skipped. Settings shows whether it is installed now.";
        _ffmpegWarning.Visible = _ffmpegFound == false && NearDuplicateSearch.IncludesVideos(SelectedMedia);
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
        _intro.Text = "Smaller or lower-quality copies of the same photo or video, such as WhatsApp versions. " +
                      "Nothing moves until you have looked at them.";
        _setupScroll.Visible = true;
        _running.Visible = false;
        _results.Visible = false;
        _grid.Rows.Clear();
        _thumbnails?.Clear();
        ShowButtons(_find);
        _status.Text = $"Copies you choose are moved to {SimilarFinder.SimilarFolder}, never deleted.";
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

        _progressTitle.Text = p.Stage switch
        {
            ScanStage.ReadingPictures => counting ? $"Reading pictures: {p.Done} of {p.Total}" : "No pictures to read",
            ScanStage.ComparingPictures => "Comparing the pictures...",
            ScanStage.ReadingVideos => counting ? $"Reading videos: {p.Done} of {p.Total}" : "No videos to read",
            _ => "Comparing the videos...",
        };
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
            NearDuplicateResult result = await Task.Run(() => NearDuplicateSearch.RunAsync(request, progress, cancellation.Token));

            await Task.Yield(); // let the last progress report paint first
            _cancellation = null;
            if (result.VideosSkipped)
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

    private void ShowResults(NearDuplicateResult result, TimeSpan elapsed)
    {
        _intro.Text = result.Candidates.Count > 0
            ? $"Searched {_root}. Untick the copies you want to keep where they are, then move the rest. " +
              "Tick Move both where neither file is worth keeping there. Keys: Space for Move copy, Enter for Move both."
            : $"Searched {_root}.";
        _running.Visible = false;
        _setupScroll.Visible = false;
        _results.Visible = true;
        _resultTitle.Text = $"{NearDuplicateSearch.Describe(result, _searched)}, in {ProgressEstimate.Duration(elapsed)}";

        List<string> notes = [];
        if (result.VideosSkipped)
        {
            notes.Add("Videos were skipped: ffmpeg was not found.");
        }

        if (result.Unreadable > 0)
        {
            notes.Add($"{Wording.Plural(result.Unreadable, "file")} could not be read (damaged, or a format this Windows cannot open).");
        }

        _resultNotes.Text = string.Join(Environment.NewLine, notes);
        _resultNotes.Visible = notes.Count > 0;

        _thumbnails ??= CreateThumbnails();
        _thumbnails.Clear();
        int thumb = LogicalToDeviceUnits(ThumbLogical);
        _grid.Columns[MoveColumn]!.Width = LogicalToDeviceUnits(88);
        _grid.Columns[MoveBothColumn]!.Width = LogicalToDeviceUnits(88);
        _grid.Columns[KeptColumn]!.Width = _grid.Columns[CopyColumn]!.Width = thumb + LogicalToDeviceUnits(12);
        _grid.RowTemplate.Height = thumb + LogicalToDeviceUnits(12);
        _grid.Rows.Clear();
        foreach (SimilarCandidate c in result.Candidates)
        {
            DataGridViewRow row = _grid.Rows[_grid.Rows.Add()];
            row.Tag = c; // before the boxes: ticking one reads it
            row.Cells[MoveColumn].Value = true;
            if (SimilarityRules.IsInReviewedFolder(c.KeeperPath))
            {
                // A text of its own: the column's empty value is an unticked box, which a text cell cannot show.
                row.Cells[MoveBothColumn] = new DataGridViewTextBoxCell
                {
                    ValueType = typeof(string),
                    Value = "—",
                    Style = { Alignment = DataGridViewContentAlignment.MiddleCenter, NullValue = "" },
                };
                row.Cells[MoveBothColumn].ReadOnly = true;
            }
            else
            {
                row.Cells[MoveBothColumn].Value = false;
            }

            row.Cells[DetailsColumn].Value = Describe(c);
        }

        bool mixed = result.PictureCopies > 0 && result.VideoCopies > 0;
        _showAll.Text = $"All ({result.Candidates.Count})";
        _showPictures.Text = $"Pictures ({result.PictureCopies})";
        _showVideos.Text = $"Videos ({result.VideoCopies})";
        _showLabel.Visible = _showAll.Visible = _showPictures.Visible = _showVideos.Visible = mixed;
        // One link per list, named after what it lists: a single "report" link opened both files.
        ShowReportLink(_openPictureReport, result.Reports.FirstOrDefault(r => !NearDuplicateSearch.IsVideoReport(r)));
        ShowReportLink(_openVideoReport, result.Reports.FirstOrDefault(NearDuplicateSearch.IsVideoReport));
        _openSimilar.Visible = _openLog.Visible = false;
        _listCard.Visible = result.Candidates.Count > 0;
        _resultLinks.Visible = mixed || result.Reports.Count > 0;
        Filter(null);
        ShowButtons(result.Candidates.Count > 0 ? [_newSearch, _checkAll, _uncheckAll, _move] : [_newSearch]);
        UpdateChecked();
        UpdateAcceptButton();
        PreloadThumbnails();
    }

    /// <summary>Loads the pictures of the rows further down too, so that they are there when scrolling.</summary>
    private void PreloadThumbnails() => _thumbnails?.Preload(_grid.Rows.Cast<DataGridViewRow>()
        .Select(r => r.Tag).OfType<SimilarCandidate>()
        .SelectMany(c => new[] { (c.KeeperPath, c.IsVideo), (c.CopyPath, c.IsVideo) }));

    /// <summary>The waiting pictures are drawn in the colours of the look: draw them again.</summary>
    private void OnThemeChanged(object? sender, EventArgs e)
    {
        _thumbnails?.RefreshPlaceholders();
        _grid.Invalidate();
    }

    private ThumbnailLoader CreateThumbnails()
    {
        var loader = new ThumbnailLoader(LogicalToDeviceUnits(ThumbLogical), () => _gate.Running is not null);
        _gate.Ended += (_, _) => loader.Continue();
        loader.Loaded += (_, _) => _grid.Invalidate();
        return loader;
    }

    private string Describe(SimilarCandidate c) => string.Join(Environment.NewLine,
        $"Kept:  {Relative(c.KeeperPath)}",
        $"       {c.KeeperWidth}x{c.KeeperHeight}, {Wording.FileSize(c.KeeperSize)}" +
        (SimilarityRules.IsInReviewedFolder(c.KeeperPath) ? ", always kept (reviewed day folder)" : ""),
        $"Copy:  {Relative(c.CopyPath)}",
        $"       {c.CopyWidth}x{c.CopyHeight}, {Wording.FileSize(c.CopySize)}",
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
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.Visible)
            {
                row.Cells[MoveColumn].Value = value;
            }
        }

        UpdateChecked();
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
        bool value = !rows.All(r => r.Cells[column].Value is true);
        foreach (DataGridViewRow row in rows)
        {
            row.Cells[column].Value = value;
        }
    }

    private List<DataGridViewRow> CheckedRows() =>
        [.. _grid.Rows.Cast<DataGridViewRow>().Where(r => r.Cells[MoveColumn].Value is true)];

    private void UpdateChecked()
    {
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
        (SimilarCandidate)row.Tag! with { MoveKeeper = row.Cells[MoveBothColumn].Value is true };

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
        var progress = new Progress<string>(message => _status.Text = message);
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
            // Also the rows of other copies of a kept file that moved: they have nothing left to be compared with.
            var moved = movedFiles.Select(m => m.CopyPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (DataGridViewRow row in _grid.Rows.Cast<DataGridViewRow>().ToList())
            {
                if (row.Tag is SimilarCandidate c && (moved.Contains(c.CopyPath) || moved.Contains(c.KeeperPath)))
                {
                    _grid.Rows.Remove(row);
                }
            }

            bool any = moved.Count > 0 || File.Exists(Path.Combine(_root, SimilarFinder.LogFileName));
            _openSimilar.Visible = _openLog.Visible = any;
            _resultLinks.Visible = true;
            ShowRowsLeft();
            _thumbnails?.Resume();
            PreloadThumbnails();
        }
    }

    /// <summary>The list after some rows were moved.</summary>
    private void ShowRowsLeft()
    {
        SetMoving(false);
        // Their counts are from the search, so they go once rows have left the list.
        _showLabel.Visible = _showAll.Visible = _showPictures.Visible = _showVideos.Visible = false;
        Filter(null);
        _listCard.Visible = _grid.Rows.Count > 0;
        ShowButtons(_grid.Rows.Count > 0 ? [_newSearch, _checkAll, _uncheckAll, _move] : [_newSearch]);
        UpdateChecked();
        if (_grid.Rows.Count == 0)
        {
            _intro.Text = $"Searched {_root}.";
            _status.Text = "No copies left to review.";
        }
    }

    private void SetMoving(bool moving)
    {
        _moving = moving;
        Cursor = moving ? Cursors.WaitCursor : Cursors.Default;
        _grid.Enabled = _checkAll.Enabled = _uncheckAll.Enabled = _newSearch.Enabled = !moving;
        _move.Enabled = !moving;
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
