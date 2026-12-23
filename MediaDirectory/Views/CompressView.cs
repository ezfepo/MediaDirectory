using System.ComponentModel;
using System.Data;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MediaDirectory;

/// <summary>
/// The "Compress videos" section. First a folder and the quality; then the videos it holds, grouped by what can be done
/// with them, with the space the checked ones need; while compressing, the progress; at the end what was saved, and the
/// videos that could not be done, ready to try again. Originals are moved to <c>_originals</c>, never deleted.
/// </summary>
internal sealed class CompressView : UserControl, IShortcutPage
{
    private const string Product = "Media Directory";
    private readonly OperationGate _gate;
    private const string Checked = "Compress";
    private const string Index = "Index";
    private const string Seconds = "Seconds";
    private const string StateColumn = "State";
    private const uint KeepAwake = 0x80000001; // ES_CONTINUOUS | ES_SYSTEM_REQUIRED
    private const uint AllowSleep = 0x80000000; // ES_CONTINUOUS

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
    private readonly CheckBox _subfolders = new() { Text = "Include subfolders", AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
    private readonly NumericUpDown _mbps = new()
    {
        Minimum = (decimal)AppSettings.MinMbps,
        Maximum = (decimal)AppSettings.MaxMbps,
        DecimalPlaces = 1,
        Increment = 0.5m,
        Width = 70,
        Anchor = AnchorStyles.Right,
        TextAlign = HorizontalAlignment.Right,
    };
    private readonly CheckBox _fast = new() { Text = "Fast mode (quicker, slightly lower quality)", AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
    private readonly Card _ffmpegCard = new();
    private readonly Button _installFfmpeg = Theme.SecondaryButton("Install ffmpeg");
    private readonly LinkLabel _checkFfmpeg = new() { Text = "Check again", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(12, 0, 0, 0) };

    // Scanning.
    private readonly TableLayoutPanel _scanning = Stack();
    private readonly Label _scanTitle = new() { AutoSize = true, Font = Theme.Heading, ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 6) };
    private readonly ThinProgressBar _scanBar = new() { AccessibleName = "Scan progress" };

    // The list, while compressing and after.
    private readonly TableLayoutPanel _list = new() { Dock = DockStyle.Fill, ColumnCount = 1, Margin = Padding.Empty };
    private readonly Card _progressCard = new();
    private readonly Label _progressTitle = new() { AutoSize = true, Font = Theme.Heading, ForeColor = Theme.Text, Anchor = AnchorStyles.Left };
    private readonly Label _timeLeft = new() { AutoSize = true, Font = Theme.Small, ForeColor = Theme.Muted, Anchor = AnchorStyles.Right };
    private readonly ThinProgressBar _bar = new() { AccessibleName = "Compression progress" };
    private readonly Label _progressDetail = new() { AutoSize = true, Dock = DockStyle.Fill, Font = Theme.Small, ForeColor = Theme.Muted };
    private readonly FlowLayoutPanel _resultLinks = new() { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 4, 0, 0) };
    private readonly LinkLabel _showFailed = ResultLink("Show the ones not done");
    private readonly LinkLabel _openOriginals = ResultLink($"Open {VideoCompressor.OriginalsFolder}");
    private readonly LinkLabel _openLog = ResultLink("Open the log");
    private readonly Tile _candidatesTile = new("Worth compressing");
    private readonly Tile _convertTile = new("To convert to mp4");
    private readonly Tile _smallTile = new("Already small");
    private readonly Tile _skippedTile = new("Left alone");
    private readonly Label _totals = new() { AutoSize = true, Dock = DockStyle.Fill, Font = Theme.Body, ForeColor = Theme.Text };
    private readonly Label _space = new() { AutoSize = true, Dock = DockStyle.Fill, Font = Theme.Small };
    private readonly LinkLabel _clearFilters = new() { Text = "Show all", AutoSize = true, Anchor = AnchorStyles.Right };
    private readonly Card _gridCard = new() { AutoSize = false, Dock = DockStyle.Fill, Padding = new Padding(4) };
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        BackgroundColor = Theme.Card,
        BorderStyle = BorderStyle.None,
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
        GridColor = Theme.Separator,
        EnableHeadersVisualStyles = false,
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
        AccessibleName = "Videos",
        Margin = Padding.Empty,
    };
    private readonly GridFilterRow _filters;

    // Footer.
    private readonly Label _status = new()
    {
        Dock = DockStyle.Fill,
        AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = Theme.Muted,
        Font = Theme.Small,
    };
    private readonly Button _scan = Theme.PrimaryButton("Scan videos");
    private readonly Button _cancel = Theme.SecondaryButton("Cancel");
    private readonly Button _newScan = Theme.SecondaryButton("New scan");
    private readonly Button _checkCandidates = Theme.SecondaryButton("Check all worth compressing");
    private readonly Button _checkConvert = Theme.SecondaryButton("Check all to convert");
    private readonly Button _uncheckAll = Theme.SecondaryButton("Uncheck all");
    private readonly Button _retry = Theme.SecondaryButton("Try again");
    private readonly Button _compress = Theme.PrimaryButton("Compress");
    private readonly Button[] _buttons;

    private List<VideoInfo> _videos = [];
    private DataTable _table = new();
    private string _root = "";
    private CancellationTokenSource? _cancellation;
    private bool _loading;
    private bool? _ffmpegFound;
    private List<CompressFailure> _failures = [];
    private Stopwatch? _clock;
    private int _currentIndex;

    public CompressView(AppSettings settings, Action save, OperationGate gate)
    {
        _settings = settings;
        _save = save;
        _gate = gate;
        Dock = DockStyle.Fill;
        BackColor = Theme.Content;
        Font = Theme.Body;

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(36, 28, 36, 20) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(Theme.TitleLabel("Compress videos"));
        _intro = Theme.MutedLabel("");
        _intro.Margin = new Padding(0, 0, 0, 18);
        root.Controls.Add(_intro);

        _filters = new GridFilterRow(_grid);
        BuildSetup();
        BuildScanning();
        BuildList();
        var body = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        _setup.Dock = DockStyle.Top;
        _setupScroll.Controls.Add(_setup);
        _scanning.Dock = DockStyle.Top;
        body.Controls.Add(_list);
        body.Controls.Add(_scanning);
        body.Controls.Add(_setupScroll);
        root.Controls.Add(body);
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        root.Controls.Add(Theme.Line(Theme.Border));
        _buttons = [_cancel, _newScan, _checkCandidates, _checkConvert, _uncheckAll, _retry, _compress, _scan];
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
        _folder.Text = settings.CompressFolder.Length > 0 ? settings.CompressFolder : settings.RecentFolders.FirstOrDefault() ?? settings.LibraryPath;

        _browse.Click += (_, _) => Browse();
        _mbps.ValueChanged += (_, _) => Store(() => _settings.VideoTargetMbps = (double)_mbps.Value);
        _fast.CheckedChanged += (_, _) => Store(() => _settings.VideoFastMode = _fast.Checked);
        _subfolders.CheckedChanged += (_, _) => Store(() => _settings.CompressSubfolders = _subfolders.Checked);
        _installFfmpeg.Click += async (_, _) => await InstallFfmpegAsync();
        _checkFfmpeg.LinkClicked += async (_, _) =>
        {
            _ffmpegFound = null;
            FfmpegInstaller.RefreshPath();
            await CheckFfmpegAsync();
        };
        _scan.Click += async (_, _) => await ScanAsync();
        _cancel.Click += (_, _) => Cancel();
        _newScan.Click += (_, _) => ShowSetup();
        _checkCandidates.Click += (_, _) => SetChecked(v => v.State == VideoState.Candidate, true);
        _checkConvert.Click += (_, _) => SetChecked(v => v.State == VideoState.Convert, true);
        _uncheckAll.Click += (_, _) => SetChecked(_ => true, false);
        _compress.Click += async (_, _) => await CompressAsync(CheckedVideos());
        _retry.Click += async (_, _) => await CompressAsync([.. _failures.Select(f => f.Video)]);
        _clearFilters.LinkClicked += (_, _) => _filters.Clear();
        _showFailed.LinkClicked += (_, _) => _filters.Extra = "[Status] LIKE 'failed:*'";
        _openOriginals.LinkClicked += (_, _) => OpenWithShell(Path.Combine(_root, VideoCompressor.OriginalsFolder));
        _openLog.LinkClicked += (_, _) => OpenWithShell(Path.Combine(_root, CompressionRun.LogFileName));
        _candidatesTile.Show.LinkClicked += (_, _) => _filters.Extra = $"[{StateColumn}] = '{VideoState.Candidate}'";
        _convertTile.Show.LinkClicked += (_, _) => _filters.Extra = $"[{StateColumn}] = '{VideoState.Convert}'";
        _smallTile.Show.LinkClicked += (_, _) => _filters.Extra = $"[{StateColumn}] = '{VideoState.AlreadySmall}'";
        _skippedTile.Show.LinkClicked += (_, _) => _filters.Extra = $"[{StateColumn}] IN ('{VideoState.Hdr}', '{VideoState.Unreadable}')";
        _filters.Filtered += (_, _) => UpdateTotals();
        VisibleChanged += async (_, _) =>
        {
            if (Visible)
            {
                ApplySettings();
                UpdateTotals(); // the free space may have changed, e.g. after deleting _originals
                UpdateAcceptButton();
                await CheckFfmpegAsync();
            }
        };
        ShowSetup();
    }

    /// <summary>True while scanning or compressing; the main window does not close then.</summary>
    public bool IsBusy => _cancellation is not null;

    public void FocusFind()
    {
        if (_filters.Visible && _filters.Controls.OfType<TextBox>().FirstOrDefault(t => t.Visible) is { } filter)
        {
            filter.Focus(); // the File filter of the list
        }
        else if (_folder.Visible)
        {
            _folder.Focus();
        }
    }

    public bool ReadAgain() => false;

    public bool CancelRunning()
    {
        if (_cancellation is null || !_cancel.Enabled)
        {
            return false;
        }

        if (MessageBox.Show(FindForm(), "Stop now? A video being compressed keeps its original; the ones already done stay done.",
                Product, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
        {
            Cancel();
        }

        return true;
    }

    /// <summary>The button Enter presses: only "Scan videos". Compressing always needs a click.</summary>
    public Button? RunButton => !IsBusy && _setupScroll.Visible && _scan.Enabled ? _scan : null;

    /// <summary>Shows the stored options, which may have changed in Settings.</summary>
    public void ApplySettings()
    {
        if (IsBusy)
        {
            return;
        }

        _loading = true;
        _mbps.Value = Math.Clamp((decimal)_settings.VideoTargetMbps, _mbps.Minimum, _mbps.Maximum);
        _fast.Checked = _settings.VideoFastMode;
        _subfolders.Checked = _settings.CompressSubfolders;
        string text = _folder.Text;
        _folder.Items.Clear();
        _folder.Items.AddRange([.. new[] { _settings.CompressFolder }
            .Concat(_settings.RecentFolders)
            .Append(_settings.LibraryPath)
            .Where(f => f.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)]);
        _folder.Text = text;
        _loading = false;
    }

    private void BuildSetup()
    {
        var folderCard = new Card();
        folderCard.AddRow(new Label { Text = "Folder with videos", Font = Theme.Strong, AutoSize = true, Margin = new Padding(0, 0, 0, 6) });
        var folderRow = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = Padding.Empty };
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        folderRow.Controls.Add(_folder, 0, 0);
        folderRow.Controls.Add(_browse, 1, 0);
        folderCard.AddRow(folderRow);
        folderCard.AddRow(_subfolders);
        folderCard.AddRow(Theme.MutedLabel(
            "Scanning only reads the videos. Nothing changes until you check some and press Compress.", Theme.Small));
        _setup.Controls.Add(folderCard);

        var quality = new Card();
        quality.AddRow(new Label { Text = "Quality", Font = Theme.Strong, AutoSize = true, Margin = new Padding(0, 0, 0, 4) });
        var mbpsRow = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = new Padding(0, 2, 0, 2) };
        mbpsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        mbpsRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        mbpsRow.Controls.Add(new Label { Text = "Target for 1080p video (Mbps; other sizes are scaled)", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        mbpsRow.Controls.Add(_mbps, 1, 0);
        quality.AddRow(mbpsRow);
        quality.AddRow(_fast);
        quality.AddRow(Theme.MutedLabel(
            "Videos are re-encoded to H.265 and keep their dates, place and camera. Small videos in old formats (.avi, .mov...) " +
            $"can be converted to mp4 instead. Every original is moved to {VideoCompressor.OriginalsFolder}; space is freed only " +
            "when you delete that folder yourself.", Theme.Small));
        _setup.Controls.Add(quality);

        _ffmpegCard.AddRow(new Label { Text = "ffmpeg is needed", Font = Theme.Strong, AutoSize = true, ForeColor = Theme.Warning, Margin = new Padding(0, 0, 0, 4) });
        _ffmpegCard.AddRow(Theme.MutedLabel(
            "It is a free tool that is not installed on this PC. Install ffmpeg downloads it with winget, in a window where you can " +
            "follow it. Sorting photos and videos works without it.", Theme.Small));
        var ffmpegRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
        ffmpegRow.Controls.AddRange([_installFfmpeg, _checkFfmpeg]);
        _ffmpegCard.AddRow(ffmpegRow);
        _ffmpegCard.Visible = false;
        _setup.Controls.Add(_ffmpegCard);
    }

    private void BuildScanning()
    {
        var card = new Card();
        card.AddRow(_scanTitle);
        card.AddRow(_scanBar);
        _scanning.Controls.Add(card);
    }

    private void BuildList()
    {
        _list.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _list.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _list.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _list.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _list.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var heading = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = Padding.Empty };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        heading.Controls.Add(_progressTitle, 0, 0);
        heading.Controls.Add(_timeLeft, 1, 0);
        _progressCard.AddRow(heading);
        _progressCard.AddRow(_bar);
        _progressCard.AddRow(_progressDetail);
        _resultLinks.Controls.AddRange([_showFailed, _openOriginals, _openLog]);
        _progressCard.AddRow(_resultLinks);
        _list.Controls.Add(_progressCard, 0, 0);

        var tiles = new TableLayoutPanel { ColumnCount = 4, AutoSize = true, Dock = DockStyle.Top, Margin = Padding.Empty };
        Tile[] all = [_candidatesTile, _convertTile, _smallTile, _skippedTile];
        for (int i = 0; i < all.Length; i++)
        {
            tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            all[i].Card.Margin = new Padding(i == 0 ? 0 : 6, 0, i == all.Length - 1 ? 0 : 6, 16);
            all[i].Card.Dock = DockStyle.Fill;
            tiles.Controls.Add(all[i].Card, i, 0);
        }

        _list.Controls.Add(tiles, 0, 1);

        var selection = new Card { Padding = new Padding(18, 10, 18, 10) };
        var totalsRow = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = Padding.Empty };
        totalsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        totalsRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        totalsRow.Controls.Add(_totals, 0, 0);
        totalsRow.Controls.Add(_clearFilters, 1, 0);
        selection.AddRow(totalsRow);
        selection.AddRow(_space);
        _list.Controls.Add(selection, 0, 2);

        _grid.ColumnHeadersDefaultCellStyle.Font = Theme.Strong;
        Theme.StyleGrid(_grid);
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty)
            {
                _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            }
        };
        _grid.CellValueChanged += (_, _) => UpdateTotals();
        // Videos Compress would do nothing with ("already small", HDR, unreadable, done) have no box to check.
        _grid.CellBeginEdit += (_, e) =>
        {
            if (e.RowIndex >= 0 && _grid.Columns[e.ColumnIndex].Name == Checked && !CanProcess(VideoAt(e.RowIndex)))
            {
                e.Cancel = true;
            }
        };
        _grid.CellPainting += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && _grid.Columns[e.ColumnIndex].Name == Checked && !CanProcess(VideoAt(e.RowIndex)))
            {
                e.PaintBackground(e.CellBounds, (e.State & DataGridViewElementStates.Selected) != 0);
                e.Handled = true;
            }
        };
        FileMenu.Attach(_grid, row => VideoAt(row).Path, menu => // double-click plays the video
        {
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Check selected rows", null, (_, _) => CheckSelected()).Enabled = !IsBusy;
        });

        // The filter boxes sit right above the grid, inside the same card.
        var gridArea = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        gridArea.Controls.Add(_grid);
        gridArea.Controls.Add(_filters);
        _gridCard.AddRow(gridArea);
        _gridCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _list.Controls.Add(_gridCard, 0, 3);
    }

    private static TableLayoutPanel Stack()
    {
        var stack = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Margin = Padding.Empty };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return stack;
    }

    private static LinkLabel ResultLink(string text) =>
        new() { Text = text, AutoSize = true, Margin = new Padding(0, 2, 18, 2) };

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
        using var dialog = new FolderBrowserDialog { ShowNewFolderButton = false };
        if (Directory.Exists(_folder.Text.Trim()))
        {
            dialog.InitialDirectory = _folder.Text.Trim();
        }

        if (dialog.ShowDialog(FindForm()) == DialogResult.OK)
        {
            _folder.Text = dialog.SelectedPath;
        }
    }

    /// <summary>Looks for ffmpeg off the UI thread (it starts two processes), once until asked again.</summary>
    private async Task CheckFfmpegAsync()
    {
        if (_ffmpegFound is not null)
        {
            return;
        }

        _ffmpegFound = await Task.Run(VideoCompressor.IsToolAvailable);
        _ffmpegCard.Visible = _ffmpegFound == false;
        _scan.Enabled = _ffmpegFound == true;
        if (_setupScroll.Visible)
        {
            _status.Text = _ffmpegFound == true ? "" : "Install ffmpeg to scan and compress videos.";
        }

        UpdateAcceptButton();
    }

    private async Task InstallFfmpegAsync()
    {
        using IDisposable? turn = _gate.TryStart("The ffmpeg install", "Compress videos");
        if (turn is null)
        {
            MessageBox.Show(FindForm(), _gate.BusyMessage, Product, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _installFfmpeg.Enabled = false;
        _status.Text = "Installing ffmpeg: follow the window that opened...";
        try
        {
            bool installed = await FfmpegInstaller.InstallAsync(CancellationToken.None);
            if (!installed)
            {
                MessageBox.Show(FindForm(), "ffmpeg is still not available. To see why, run this in a terminal and then restart the app:" +
                    $"{Environment.NewLine}{Environment.NewLine}{FfmpegInstaller.Command}", Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        catch (Win32Exception)
        {
            MessageBox.Show(FindForm(), "winget is not available on this PC. Download ffmpeg from https://ffmpeg.org/download.html, " +
                "add its bin folder to PATH and restart the app.", Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _installFfmpeg.Enabled = true;
            _ffmpegFound = null;
            await CheckFfmpegAsync();
        }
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
        _intro.Text = "Re-encodes large videos to H.265 to save space, and turns old formats into mp4.";
        _setupScroll.Visible = true;
        _scanning.Visible = false;
        _list.Visible = false;
        ShowButtons(_scan);
        _status.Text = _ffmpegFound == false ? "Install ffmpeg to scan and compress videos." : "";
        ApplySettings();
        UpdateAcceptButton();
    }

    private async Task ScanAsync()
    {
        using IDisposable? turn = _gate.TryStart("A video scan", "Compress videos");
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

        string root = Path.GetFullPath(folder);
        _settings.CompressFolder = folder;
        _save();
        bool subfolders = _subfolders.Checked;
        double mbps = (double)_mbps.Value;
        _intro.Text = $"Reading the videos of {root}.";
        _setupScroll.Visible = false;
        _list.Visible = false;
        _scanning.Visible = true;
        _scanTitle.Text = "Looking for videos...";
        _scanBar.Indeterminate = true;
        ShowButtons(_cancel);
        _cancel.Enabled = true;
        _status.Text = "Scanning only reads the videos.";
        var counts = new Progress<(int Done, int Total)>(p =>
        {
            _scanBar.Indeterminate = p.Total == 0;
            _scanBar.Maximum = Math.Max(1, p.Total);
            _scanBar.Value = p.Done;
            _gate.Report(p.Total > 0 ? (double)p.Done / p.Total : 0);
            _scanTitle.Text = p.Total == 0 ? "No videos found" : $"Reading {p.Done} of {Wording.Plural(p.Total, "video")}";
        });

        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        UpdateAcceptButton();
        try
        {
            List<VideoInfo> videos = await Task.Run(() => VideoCompressor.ScanAsync(root, subfolders, mbps, null, cancellation.Token, counts));
            _cancellation = null;
            _videos = videos;
            _root = root;
            _failures = [];
            ShowList();
        }
        catch (OperationCanceledException)
        {
            _cancellation = null;
            ShowSetup();
            _status.Text = "Scan cancelled.";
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

    private void ShowList()
    {
        _intro.Text = $"Videos in {_root}. Double-click a row to play it, right-click for more.";
        _setupScroll.Visible = false;
        _scanning.Visible = false;
        _list.Visible = true;
        _progressCard.Visible = false;
        Fill();
        ShowSummary();
        ShowListButtons();
        UpdateAcceptButton();
    }

    private void ShowListButtons()
    {
        ShowButtons(_failures.Count > 0
            ? [_newScan, _checkCandidates, _checkConvert, _uncheckAll, _retry, _compress]
            : [_newScan, _checkCandidates, _checkConvert, _uncheckAll, _compress]);
        _retry.Text = _failures.Count == 1 ? "Try the 1 not done again" : $"Try the {_failures.Count} not done again";
        _status.Text = "";
        UpdateTotals();
    }

    private void ShowSummary()
    {
        ScanSummary s = ScanSummary.Of(_videos);
        _candidatesTile.Set(s.Candidates, s.Candidates > 0 ? $"saves about {Wording.SizeText(s.PossibleSaving)}" : "nothing to save");
        _convertTile.Set(s.ToConvert, "old formats");
        _smallTile.Set(s.AlreadySmall, "nothing to gain");
        _skippedTile.Set(s.Skipped, "HDR or unreadable");
    }

    private void Fill()
    {
        var table = new DataTable();
        table.Columns.Add(Checked, typeof(bool));
        table.Columns.Add("File", typeof(string));
        table.Columns.Add("Resolution", typeof(string));
        table.Columns.Add("Duration", typeof(TimeSpan));
        table.Columns.Add("Size MB", typeof(double));
        table.Columns.Add("Mbps", typeof(double));
        table.Columns.Add("Target Mbps", typeof(double));
        table.Columns.Add("x target", typeof(double));
        table.Columns.Add("Estimated MB", typeof(double));
        table.Columns.Add("Saves MB", typeof(double));
        table.Columns.Add("Status", typeof(string));
        table.Columns.Add(Index, typeof(int));
        table.Columns.Add(Seconds, typeof(double));
        table.Columns.Add(StateColumn, typeof(string));

        for (int i = 0; i < _videos.Count; i++)
        {
            VideoInfo v = _videos[i];
            double target = v.TargetKbps / 1000.0;
            table.Rows.Add(
                false,
                Path.GetRelativePath(_root, v.Path),
                v.Width > 0 ? $"{v.Width}x{v.Height}" : "",
                TimeSpan.FromSeconds(Math.Round(v.Seconds)),
                Megabytes(v.Size),
                Math.Round(v.Mbps, 1),
                Math.Round(target, 1),
                target > 0 ? Math.Round(v.Mbps / target, 1) : 0,
                Megabytes(v.EstimatedSize),
                Megabytes(v.EstimatedSaving),
                v.State switch
                {
                    VideoState.Candidate => "worth compressing",
                    VideoState.AlreadySmall => "already small",
                    VideoState.Hdr => "HDR, skipped",
                    VideoState.Convert => "convert to mp4",
                    _ => "unreadable",
                },
                i,
                Math.Round(v.Seconds, 1),
                v.State.ToString());
        }

        table.DefaultView.Sort = "[Saves MB] DESC";
        _table = table;
        _grid.DataSource = table;

        foreach (DataGridViewColumn column in _grid.Columns)
        {
            column.ReadOnly = column.Name != Checked;
            column.AutoSizeMode = DataGridViewAutoSizeColumnMode.DisplayedCells;
        }

        _grid.Columns["File"]!.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        _grid.Columns["File"]!.MinimumWidth = LogicalToDeviceUnits(260); // else a narrow window squeezes it away
        _grid.Columns[Index]!.Visible = false;
        _grid.Columns[Seconds]!.Visible = false;
        _grid.Columns[StateColumn]!.Visible = false;
        _filters.Build(table, ["Resolution", "Status"], new() { ["Duration"] = Seconds });
        UpdateTotals();
    }

    private VideoInfo Video(DataRow row) => _videos[(int)row[Index]];

    private VideoInfo VideoAt(int rowIndex) => Video(((DataRowView)_grid.Rows[rowIndex].DataBoundItem!).Row);

    private void SetChecked(Func<VideoInfo, bool> filter, bool value)
    {
        // Checking applies to what the filters show; unchecking applies to everything.
        IEnumerable<DataRow> rows = value
            ? _table.DefaultView.Cast<DataRowView>().Select(r => r.Row)
            : _table.Rows.Cast<DataRow>();
        foreach (DataRow row in rows.Where(r => filter(Video(r))).ToArray())
        {
            row[Checked] = value;
        }

        _grid.Refresh();
        UpdateTotals();
    }

    private void CheckSelected()
    {
        DataRow[] rows = [.. _grid.SelectedRows.Cast<DataGridViewRow>().Select(r => ((DataRowView)r.DataBoundItem!).Row)];
        foreach (DataRow row in rows)
        {
            row[Checked] = CanProcess(Video(row));
        }

        UpdateTotals();
    }

    private static bool CanProcess(VideoInfo video) => video.CanProcess;

    /// <summary>The checked videos the filters show: hidden ones are never compressed.</summary>
    private List<VideoInfo> CheckedVideos() =>
        [.. _table.DefaultView.Cast<DataRowView>()
            .Where(r => r.Row[Checked] is true && CanProcess(Video(r.Row)))
            .Select(r => Video(r.Row))];

    private void UpdateTotals()
    {
        if (_table.Columns.Count == 0)
        {
            return;
        }

        List<VideoInfo> selected = CheckedVideos();
        long size = selected.Sum(v => v.Size);
        long estimated = selected.Sum(v => v.EstimatedSize);
        _totals.Text = selected.Count == 0
            ? "Check the videos to compress or convert."
            : $"Checked: {Wording.Plural(selected.Count, "video")}, {Wording.SizeText(size)} → about {Wording.SizeText(estimated)} (saves {Wording.SizeText(size - estimated)}).";
        if (_table.DefaultView.Count < _table.Rows.Count)
        {
            _totals.Text += $"  Showing {_table.DefaultView.Count} of {_table.Rows.Count}.";
        }

        int hidden = _table.Rows.Cast<DataRow>().Count(r => r[Checked] is true) -
                     _table.DefaultView.Cast<DataRowView>().Count(r => r.Row[Checked] is true);
        if (hidden > 0)
        {
            _totals.Text += $"  {hidden} checked but hidden will not be compressed.";
        }

        _clearFilters.Visible = _table.DefaultView.Count < _table.Rows.Count;
        UpdateSpace(selected);
        _compress.Text = selected.Count == 0 ? "Compress" : $"Compress {Wording.Plural(selected.Count, "video")}";
        _compress.Enabled = selected.Count > 0 && !IsBusy;
    }

    /// <summary>Space the checked videos need against what the scanned folder's drive has free.</summary>
    private void UpdateSpace(List<VideoInfo> selected)
    {
        if (FreeSpace() is not { } free)
        {
            _space.Text = "Free disk space: unknown for this folder.";
            _space.ForeColor = Theme.Muted;
            return;
        }

        string drive = Path.GetPathRoot(_root)!;
        if (selected.Count == 0)
        {
            _space.Text = $"Free on {drive}: {Wording.SizeText(free)}.";
            _space.ForeColor = Theme.Muted;
            return;
        }

        long required = VideoCompressor.RequiredSpace(selected);
        bool enough = free >= required;
        _space.Text = $"Space needed while working: about {Wording.SizeText(required)}. Free on {drive}: {Wording.SizeText(free)}. " +
            (enough
                ? $"Enough: about {Wording.SizeText(free - selected.Sum(v => v.EstimatedSize))} will remain free."
                : $"Not enough: {Wording.SizeText(required - free)} short. Check fewer videos or free some space.");
        _space.ForeColor = enough ? Theme.Good : Color.Firebrick;
    }

    private long? FreeSpace()
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(_root)!).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null; // e.g. a network path, which has no drive letter
        }
    }

    private async Task CompressAsync(List<VideoInfo> selected)
    {
        _grid.EndEdit();
        if (selected.Count == 0)
        {
            return;
        }

        using IDisposable? turn = _gate.TryStart("A video compression", "Compress videos");
        if (turn is null)
        {
            MessageBox.Show(FindForm(), _gate.BusyMessage, Product, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        int converting = selected.Count(v => v.State == VideoState.Convert);
        string what = string.Join(" and ", new[]
        {
            selected.Count > converting ? $"compress {Wording.Plural(selected.Count - converting, "video")}" : null,
            converting > 0 ? $"convert {Wording.Plural(converting, "video")} to mp4" : null,
        }.OfType<string>());
        string question =
            $"{char.ToUpperInvariant(what[0])}{what[1..]}?{Environment.NewLine}{Environment.NewLine}" +
            $"Each original is moved to {VideoCompressor.OriginalsFolder} inside {_root} and the new copy takes its place. " +
            "Nothing is deleted: disk space is freed only when you delete that folder yourself.";
        if (FreeSpace() is { } free && free < VideoCompressor.RequiredSpace(selected))
        {
            question += $"{Environment.NewLine}{Environment.NewLine}There is probably not enough free space for all of them: " +
                        "videos that no longer fit will be left as they are.";
        }

        if (MessageBox.Show(FindForm(), question, Product, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
        {
            return;
        }

        // Compressed originals are recorded where the duplicate check reads them.
        string library = _settings.LibraryPath.Length > 0 && Directory.Exists(_settings.LibraryPath) ? Path.GetFullPath(_settings.LibraryPath) : _root;
        bool fast = _fast.Checked;
        string root = _root;
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        SetCompressing(true);
        _progressCard.Visible = true;
        _resultLinks.Visible = false;
        _progressTitle.Text = "Starting...";
        _timeLeft.Text = "";
        _progressDetail.Text = "";
        _bar.Indeterminate = true;
        _clock = Stopwatch.StartNew();
        _currentIndex = 0;
        _ = SetThreadExecutionState(KeepAwake); // an idle PC would otherwise go to standby mid-run
        var progress = new Progress<CompressProgress>(p => ShowProgress(p, fast));
        CompressionResult result;
        try
        {
            result = await Task.Run(async () =>
            {
                string encoder = VideoCompressor.PickEncoder();
                return await CompressionRun.RunAsync(selected, root, library, encoder, fast, progress, cancellation.Token);
            });
            await Task.Yield(); // let the last progress report paint first
        }
        catch (Exception ex)
        {
            _gate.ReportFailure();
            MessageBox.Show(FindForm(), ex.Message, Product, MessageBoxButtons.OK, MessageBoxIcon.Error);
            result = new CompressionResult(selected.Count, [], [], Cancelled: true);
        }
        finally
        {
            _ = SetThreadExecutionState(AllowSleep);
            _cancellation = null;
            SetCompressing(false);
        }

        foreach (CompressedVideo done in result.Done)
        {
            MarkDone(done);
        }

        foreach (CompressFailure failure in result.Failures)
        {
            MarkFailed(failure);
        }

        _failures = [.. result.Retryable];
        ShowResult(result);
    }

    private void ShowProgress(CompressProgress p, bool fast)
    {
        if (p.Index < _currentIndex)
        {
            return; // a late report of a video that already ended
        }

        _gate.Report(p.Share);

        _currentIndex = p.Index;
        bool convert = p.Video.State == VideoState.Convert;
        _progressTitle.Text = $"{(convert ? "Converting" : "Compressing")} {p.Index + 1} of {Wording.Plural(p.Count, "video")}";
        _progressDetail.Text = $"{Path.GetRelativePath(_root, p.Video.Path)}{(fast ? " (fast mode)" : "")}. " +
            "The PC stays awake until this ends. Cancel stops this video and keeps its original.";
        _bar.Indeterminate = false;
        _bar.Maximum = 1000;
        _bar.Value = (int)Math.Round(p.Share * 1000);
        _timeLeft.Text = ProgressEstimate.Remaining(_bar.Value, 1000, _clock!.Elapsed) is { } left ? ProgressEstimate.DescribeRemaining(left) : "";
        if (p.Finished is { } done)
        {
            MarkDone(done);
        }

        if (p.Failed is { } failure)
        {
            MarkFailed(failure);
        }
    }

    private void ShowResult(CompressionResult r)
    {
        _bar.Indeterminate = false;
        _timeLeft.Text = "";
        _progressTitle.Text = r.Title;
        _progressDetail.Text = string.Join(Environment.NewLine, r.Notes());
        _resultLinks.Visible = true;
        _showFailed.Visible = r.Failures.Count > 0;
        _openOriginals.Visible = Directory.Exists(Path.Combine(_root, VideoCompressor.OriginalsFolder));
        _openLog.Visible = File.Exists(Path.Combine(_root, CompressionRun.LogFileName));
        ShowSummary();
        ShowListButtons();
        _status.Text = "Right-click a video to compare it.";
    }

    private void Cancel()
    {
        _cancellation?.Cancel();
        _cancel.Enabled = false;
        _status.Text = "Stopping...";
    }

    private void SetCompressing(bool busy)
    {
        if (_grid.Columns[Checked] is { } check)
        {
            check.ReadOnly = busy; // the grid itself stays usable, to sort and play videos meanwhile
        }

        _filters.Enabled = !busy;
        foreach (Tile tile in new[] { _candidatesTile, _convertTile, _smallTile, _skippedTile })
        {
            tile.Show.Enabled = !busy;
        }

        if (busy)
        {
            ShowButtons(_cancel);
            _cancel.Enabled = true;
            _status.Text = "";
        }

        UpdateAcceptButton();
    }

    private void MarkDone(CompressedVideo done)
    {
        foreach (DataRow row in _table.Rows)
        {
            if (Video(row) == done.Video)
            {
                VideoInfo video = done.Video;
                _videos[(int)row[Index]] = video with { Path = done.NewPath, State = VideoState.AlreadySmall, EstimatedSize = done.NewSize };
                row["File"] = Path.GetRelativePath(_root, done.NewPath);
                row[Checked] = false;
                row["Estimated MB"] = Megabytes(done.NewSize);
                row["Saves MB"] = 0.0;
                row["Status"] = video.State == VideoState.Convert ? "converted to mp4" : $"done, was {Megabytes(video.Size)} MB";
                row[StateColumn] = VideoState.AlreadySmall.ToString();
                break;
            }
        }

        UpdateTotals();
    }

    private void MarkFailed(CompressFailure failure)
    {
        foreach (DataRow row in _table.Rows)
        {
            if (Video(row) == failure.Video)
            {
                row["Status"] = $"failed: {failure.Reason}";
                break;
            }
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
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(FindForm(), ex.Message, Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    private static double Megabytes(long bytes) => Math.Round(bytes / 1048576.0, 1);

    /// <summary>A group of videos: how many, a short note and a link that shows only them.</summary>
    private sealed class Tile
    {
        private readonly Label _count = new() { AutoSize = true, Font = new Font("Segoe UI Semibold", 18f), ForeColor = Theme.Text, Margin = new Padding(0, 2, 0, 0) };
        private readonly Label _note = new() { AutoSize = true, Font = Theme.Small, ForeColor = Theme.Muted };

        public Tile(string title)
        {
            Card = new Card { Padding = new Padding(16, 12, 16, 12) };
            Card.AddRow(new Label { Text = title, AutoSize = true, Font = Theme.Strong, ForeColor = Theme.Text });
            Card.AddRow(_count);
            Card.AddRow(_note);
            Card.AddRow(Show);
        }

        public Card Card { get; }

        public LinkLabel Show { get; } = new() { Text = "Show these", AutoSize = true, Margin = new Padding(0, 6, 0, 0) };

        public void Set(int count, string note)
        {
            _count.Text = count.ToString(System.Globalization.CultureInfo.CurrentCulture);
            _note.Text = note;
            Show.Visible = count > 0;
        }
    }
}
