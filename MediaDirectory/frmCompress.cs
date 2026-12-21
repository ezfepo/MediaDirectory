using System.ComponentModel;
using System.Data;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace MediaDirectory;

/// <summary>Lists the videos of a folder with their possible savings and compresses the checked ones.</summary>
internal sealed class frmCompress : Form
{
    private const string Checked = "Compress";
    private const string Index = "Index";
    private const string Seconds = "Seconds";
    private const string LogFileName = "_mediadirectory-compression.csv";
    private const uint KeepAwake = 0x80000001; // ES_CONTINUOUS | ES_SYSTEM_REQUIRED
    private const uint AllowSleep = 0x80000000; // ES_CONTINUOUS

    private readonly TextBox _txtFolder = new();
    private readonly Button _btnSelect = new() { Text = "Browse...", AutoSize = true };
    private readonly CheckBox _chkSubfolders = new() { Text = "Include subfolders", Checked = true, AutoSize = true };
    private readonly NumericUpDown _numMbps = new()
    {
        Minimum = 2,
        Maximum = 20,
        DecimalPlaces = 1,
        Increment = 0.5m,
        Value = (decimal)VideoCompressor.DefaultMbps,
        Width = 60,
    };
    private readonly CheckBox _chkFast = new() { Text = "Fast mode (quicker, slightly lower quality)", AutoSize = true };
    private readonly Button _btnScan = new() { Text = "Scan", AutoSize = true };
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        RowHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        BackgroundColor = SystemColors.Window,
    };
    private readonly GridFilterRow _filters;
    private readonly Button _btnClearFilters = new() { Text = "Clear filters", AutoSize = true };
    private readonly Button _btnCheckAll = new() { Text = "Check all candidates", AutoSize = true };
    private readonly Button _btnCheckConvert = new() { Text = "Check all to convert", AutoSize = true };
    private readonly Button _btnUncheckAll = new() { Text = "Uncheck all", AutoSize = true };
    private readonly Button _btnCheckSelected = new() { Text = "Check selected rows", AutoSize = true };
    private readonly Button _btnCompress = new() { Text = "Compress / convert checked", AutoSize = true, Enabled = false };
    private readonly Button _btnCancel = new() { Text = "Cancel", AutoSize = true, Enabled = false };
    private readonly Label _lblTotals = new() { AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(6) };
    private readonly Label _lblSpace = new() { AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(6, 0, 6, 6) };
    private readonly Label _lblStatus = new() { Dock = DockStyle.Bottom, Height = 24, AutoEllipsis = true, Padding = new Padding(6, 0, 0, 0) };
    private readonly ProgressBar _progress = new() { Dock = DockStyle.Bottom, Height = 14 };

    private readonly string _libraryRoot;
    private List<VideoInfo> _videos = [];
    private DataTable _table = new();
    private string _scannedRoot = "";
    private readonly AppSettings? _settings;
    private readonly Action? _save;
    private bool _loading;
    private CancellationTokenSource? _cancellation;

    /// <param name="appSettings">Where the options come from and go back to, when the window is part of the main one.</param>
    public frmCompress(string folder, string libraryRoot, AppSettings? appSettings = null, Action? save = null)
    {
        _libraryRoot = libraryRoot;
        _settings = appSettings;
        _save = save;
        _txtFolder.Text = folder;

        Text = "Compress videos";
        ClientSize = new Size(1150, 620);
        MinimumSize = new Size(800, 400);
        StartPosition = FormStartPosition.CenterParent;

        // Top to bottom in the order of use, each control next to what it acts on: what to scan, then which
        // rows to check (above the list and its filters), then what was checked and the button that runs it.
        var lblFolder = new Label { Text = "Folder", AutoSize = true };
        var lblMbps = new Label { Text = "1080p target (Mbps)", AutoSize = true, Margin = new Padding(12, 3, 3, 3) };
        var settings = Row(DockStyle.Top, _txtFolder, lblFolder, _txtFolder, _btnSelect, _chkSubfolders, lblMbps, _numMbps, _btnScan);

        var spacer = new Panel { Height = 1 };
        var selection = Row(DockStyle.Top, spacer, _btnCheckAll, _btnCheckConvert, _btnCheckSelected, _btnUncheckAll, spacer, _btnClearFilters);

        var gap = new Panel { Height = 1 };
        var actions = Row(DockStyle.Bottom, gap, gap, _chkFast, _btnCompress, _btnCancel);

        _lblSpace.Font = new Font(Font, FontStyle.Bold);
        _filters = new GridFilterRow(_grid);
        _filters.Filtered += (_, _) => UpdateTotals();
        // Docking: the control added last sits outermost.
        Controls.AddRange([_grid, _filters, selection, settings, _lblTotals, _lblSpace, actions, _lblStatus, _progress]);
        Control[] tabOrder = [settings, selection, _filters, _grid, actions];
        for (int i = 0; i < tabOrder.Length; i++)
        {
            tabOrder[i].TabIndex = i;
        }
        Activated += (_, _) => UpdateTotals(); // free space may have changed, e.g. after deleting _originals
        VisibleChanged += (_, _) =>
        {
            if (Visible)
            {
                ApplySettings();
                UpdateTotals(); // inside the main window there is no Activated
            }
        };
        ApplySettings();
        _numMbps.ValueChanged += (_, _) => Store(s => s.VideoTargetMbps = (double)_numMbps.Value);
        _chkFast.CheckedChanged += (_, _) => Store(s => s.VideoFastMode = _chkFast.Checked);

        _btnSelect.Click += (_, _) => SelectFolder();
        _btnScan.Click += async (_, _) => await ScanAsync();
        _btnCheckAll.Click += (_, _) => SetChecked(row => Video(row).State == VideoState.Candidate, true);
        _btnCheckConvert.Click += (_, _) => SetChecked(row => Video(row).State == VideoState.Convert, true);
        _btnUncheckAll.Click += (_, _) => SetChecked(_ => true, false);
        _btnClearFilters.Click += (_, _) => _filters.Clear();
        VideoMenu.Attach(_grid, row => VideoAt(row).Path, menu =>
        {
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Check selected rows", null, (_, _) => CheckSelected()).Enabled = _cancellation is null;
        });
        _btnCheckSelected.Click += (_, _) => CheckSelected();
        _btnCompress.Click += async (_, _) => await CompressAsync();
        _btnCancel.Click += (_, _) => _cancellation?.Cancel();

        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty)
            {
                _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            }
        };
        _grid.CellValueChanged += (_, _) => UpdateTotals();
        _grid.CellDoubleClick += (_, e) => Play(e.RowIndex);
        FormClosing += (_, e) =>
        {
            if (_cancellation is not null)
            {
                e.Cancel = true;
                _lblStatus.Text = "Press Cancel and wait before closing.";
            }
        };
    }

    /// <summary>True while a scan or a compression runs; the main window does not close then.</summary>
    internal bool IsBusy => _cancellation is not null;

    /// <summary>Dialogs belong to the main window when this one is shown inside it.</summary>
    private IWin32Window DialogOwner => (IWin32Window?)TopLevelControl ?? this;

    /// <summary>Shows the stored options, which may have changed in Settings.</summary>
    internal void ApplySettings()
    {
        if (_settings is null || IsBusy)
        {
            return;
        }

        _loading = true;
        _numMbps.Value = Math.Clamp((decimal)_settings.VideoTargetMbps, _numMbps.Minimum, _numMbps.Maximum);
        _chkFast.Checked = _settings.VideoFastMode;
        _loading = false;
    }

    private void Store(Action<AppSettings> change)
    {
        if (_settings is null || _loading)
        {
            return;
        }

        change(_settings);
        _save?.Invoke();
    }

    /// <summary>One line of controls, vertically centred; <paramref name="stretch"/> takes the spare width.</summary>
    private static TableLayoutPanel Row(DockStyle dock, Control stretch, params Control[] controls)
    {
        var row = new TableLayoutPanel
        {
            Dock = dock,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = controls.Length,
            RowCount = 1,
            Padding = new Padding(3),
        };
        for (int i = 0; i < controls.Length; i++)
        {
            Control control = controls[i];
            row.ColumnStyles.Add(control == stretch ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.AutoSize));
            control.Anchor = control == stretch ? AnchorStyles.Left | AnchorStyles.Right : AnchorStyles.Left;
            control.TabIndex = i;
            row.Controls.Add(control, i, 0);
        }

        return row;
    }

    private void SelectFolder()
    {
        using var dialog = new FolderBrowserDialog { ShowNewFolderButton = false, SelectedPath = _txtFolder.Text };
        if (dialog.ShowDialog(DialogOwner) == DialogResult.OK)
        {
            _txtFolder.Text = dialog.SelectedPath;
        }
    }

    private async Task ScanAsync()
    {
        string root = _txtFolder.Text.Trim();
        if (!Directory.Exists(root))
        {
            MessageBox.Show(DialogOwner, "Please select a valid directory first.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (!VideoCompressor.IsToolAvailable() && !await OfferFfmpegAsync())
        {
            return;
        }

        bool subfolders = _chkSubfolders.Checked;
        double mbps = (double)_numMbps.Value;
        await RunBusyAsync(async token =>
        {
            var progress = new Progress<string>(message => _lblStatus.Text = message);
            _videos = await Task.Run(() => VideoCompressor.ScanAsync(root, subfolders, mbps, progress, token), token);
            _scannedRoot = Path.GetFullPath(root);
            Fill();
            _lblStatus.Text = $"{_videos.Count} videos, {_videos.Count(v => v.State == VideoState.Candidate)} worth compressing, {_videos.Count(v => v.State == VideoState.Convert)} to convert to mp4. Double-click a row to play it, right-click for more.";
        });
    }

    /// <summary>Explains that ffmpeg is missing and offers to install it. True once it is usable.</summary>
    private async Task<bool> OfferFfmpegAsync()
    {
        var install = new TaskDialogButton("Install ffmpeg");
        var page = new TaskDialogPage
        {
            Caption = Text,
            Heading = "ffmpeg is needed to compress videos",
            Text = "It is a free tool that is not installed on this PC. Install ffmpeg downloads it with winget, " +
                   "in a window where you can follow it. Sorting photos and videos works without it.",
            Icon = TaskDialogIcon.Warning,
            Buttons = { install, TaskDialogButton.Cancel },
        };
        if (TaskDialog.ShowDialog(DialogOwner, page) != install)
        {
            return false;
        }

        bool installed = false;
        await RunBusyAsync(async token =>
        {
            _lblStatus.Text = "Installing ffmpeg: follow the window that opened...";
            try
            {
                installed = await FfmpegInstaller.InstallAsync(token);
                _lblStatus.Text = installed ? "ffmpeg installed." : "ffmpeg was not installed.";
                if (!installed)
                {
                    MessageBox.Show(DialogOwner, $"ffmpeg is still not available. To see why, run this in a terminal and then restart the app:{Environment.NewLine}{Environment.NewLine}{FfmpegInstaller.Command}",
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Win32Exception)
            {
                _lblStatus.Text = "ffmpeg was not installed.";
                MessageBox.Show(DialogOwner, "winget is not available on this PC. Download ffmpeg from https://ffmpeg.org/download.html, add its bin folder to PATH and restart the app.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        });

        return installed;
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

        for (int i = 0; i < _videos.Count; i++)
        {
            VideoInfo v = _videos[i];
            double target = v.TargetKbps / 1000.0;
            table.Rows.Add(
                false,
                Path.GetRelativePath(_scannedRoot, v.Path),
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
                Math.Round(v.Seconds, 1));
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
        _filters.Build(table, ["Resolution", "Status"], new() { ["Duration"] = Seconds });
        UpdateTotals();
    }

    private VideoInfo Video(DataRow row) => _videos[(int)row[Index]];

    private void SetChecked(Func<DataRow, bool> filter, bool value)
    {
        // Checking applies to what the filters show; unchecking applies to everything.
        IEnumerable<DataRow> rows = value
            ? _table.DefaultView.Cast<DataRowView>().Select(r => r.Row)
            : _table.Rows.Cast<DataRow>();
        foreach (DataRow row in rows.Where(filter).ToArray())
        {
            row[Checked] = value;
        }

        _grid.Refresh();
        UpdateTotals();
    }

    private void CheckSelected()
    {
        DataRow[] rows = _grid.SelectedRows.Cast<DataGridViewRow>()
            .Select(r => ((DataRowView)r.DataBoundItem!).Row)
            .ToArray();
        foreach (DataRow row in rows)
        {
            row[Checked] = CanProcess(Video(row));
        }

        UpdateTotals();
    }

    private static bool CanProcess(VideoInfo video) => video.State is VideoState.Candidate or VideoState.Convert;

    private List<VideoInfo> CheckedVideos() =>
        _table.DefaultView.Cast<DataRowView>()
            .Where(r => r.Row[Checked] is true && CanProcess(Video(r.Row)))
            .Select(r => Video(r.Row))
            .ToList();

    private void UpdateTotals()
    {
        if (_table.Columns.Count == 0)
        {
            return;
        }

        List<VideoInfo> selected = CheckedVideos();
        long size = selected.Sum(v => v.Size);
        long estimated = selected.Sum(v => v.EstimatedSize);
        long possible = _videos.Sum(v => v.EstimatedSaving);
        _lblTotals.Text =
            $"Checked: {selected.Count} videos, {Gigabytes(size)} → about {Gigabytes(estimated)} (saves {Gigabytes(size - estimated)}).   " +
            $"All candidates would save about {Gigabytes(possible)}.";
        int hidden = _table.Rows.Cast<DataRow>().Count(r => r[Checked] is true) -
                     _table.DefaultView.Cast<DataRowView>().Count(r => r.Row[Checked] is true);
        if (_table.DefaultView.Count < _table.Rows.Count)
        {
            _lblTotals.Text += $"   Showing {_table.DefaultView.Count} of {_table.Rows.Count}.";
        }

        if (hidden > 0)
        {
            _lblTotals.Text += $"   {hidden} checked but hidden by the filters will NOT be compressed.";
        }
        UpdateSpace(selected);
        _btnCompress.Enabled = selected.Count > 0 && _cancellation is null;
    }

    /// <summary>Space the checked videos need against what the scanned folder's drive has free.</summary>
    private void UpdateSpace(List<VideoInfo> selected)
    {
        if (FreeSpace() is not { } free)
        {
            _lblSpace.Text = "Free disk space: unknown for this folder.";
            _lblSpace.ForeColor = SystemColors.ControlText;
            return;
        }

        string drive = Path.GetPathRoot(_scannedRoot)!;
        if (selected.Count == 0)
        {
            _lblSpace.Text = $"Free on {drive} {Gigabytes(free)}. Check videos to see the space they need.";
            _lblSpace.ForeColor = SystemColors.ControlText;
            return;
        }

        long required = VideoCompressor.RequiredSpace(selected);
        bool enough = free >= required;
        _lblSpace.Text =
            $"Space needed: about {Gigabytes(required)}.   Free on {drive} {Gigabytes(free)}.   " +
            (enough
                ? $"ENOUGH: about {Gigabytes(free - selected.Sum(v => v.EstimatedSize))} will remain free."
                : $"NOT ENOUGH: {Gigabytes(required - free)} short. Check fewer videos or free some space.");
        _lblSpace.ForeColor = enough ? Color.DarkGreen : Color.Firebrick;
    }

    private long? FreeSpace()
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(_scannedRoot)!).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null; // e.g. a network path, which has no drive letter
        }
    }

    private async Task CompressAsync()
    {
        _grid.EndEdit();
        List<VideoInfo> selected = CheckedVideos();
        if (selected.Count == 0)
        {
            return;
        }

        int converting = selected.Count(v => v.State == VideoState.Convert);
        string what = string.Join(" and ", new[]
        {
            selected.Count > converting ? $"compress {selected.Count - converting} videos" : null,
            converting > 0 ? $"convert {converting} videos to mp4" : null,
        }.OfType<string>());
        string question =
            $"{char.ToUpperInvariant(what[0])}{what[1..]}?{Environment.NewLine}{Environment.NewLine}" +
            $"Each original is moved to {VideoCompressor.OriginalsFolder} inside {_scannedRoot} and the new copy takes its place. " +
            "Nothing is deleted: disk space is freed only when you delete that folder yourself.";
        if (FreeSpace() is { } free && free < VideoCompressor.RequiredSpace(selected))
        {
            question += $"{Environment.NewLine}{Environment.NewLine}There is probably not enough free space for all of them: " +
                        "videos that no longer fit will be left as they are.";
        }
        if (MessageBox.Show(DialogOwner, question, Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
        {
            return;
        }

        // Record compressed originals where the duplicate check will read them.
        string library = _libraryRoot.Length > 0 && Directory.Exists(_libraryRoot) ? Path.GetFullPath(_libraryRoot) : _scannedRoot;
        bool fast = _chkFast.Checked;
        string logPath = Path.Combine(_scannedRoot, LogFileName);
        while (selected.Count > 0)
        {
            (int done, long saved, bool cancelled, List<CompressFailure> failures) =
                await RunBatchAsync(selected, library, fast, logPath);
            _lblStatus.Text = $"Done {done} of {selected.Count}.";

            bool anyConverted = selected.Any(v => v.State == VideoState.Convert);
            using var result = new frmCompressResult(selected.Count, done, saved, cancelled, failures, _scannedRoot, logPath, anyConverted);
            result.Icon = Icon;
            if (result.ShowDialog(DialogOwner) != DialogResult.Retry)
            {
                break;
            }

            selected = failures.Select(f => f.Video).ToList();
        }
    }

    private async Task<(int Done, long Saved, bool Cancelled, List<CompressFailure> Failures)> RunBatchAsync(
        List<VideoInfo> selected, string library, bool fast, string logPath)
    {
        int done = 0;
        long saved = 0;
        bool cancelled = false;
        List<CompressFailure> failures = [];

        await RunBusyAsync(async token =>
        {
            using CancellationTokenRegistration registration = token.Register(() => cancelled = true);
            string encoder = VideoCompressor.PickEncoder();
            double total = selected.Sum(v => v.Seconds);
            double finished = 0;

            foreach (VideoInfo video in selected)
            {
                token.ThrowIfCancellationRequested();
                string name = Path.GetFileName(video.Path);
                bool convert = video.State == VideoState.Convert;
                _lblStatus.Text = $"{(convert ? "Converting" : "Compressing")} {done + failures.Count + 1} of {selected.Count} ({(convert ? "mp4" : encoder)}{(fast ? ", fast" : "")}): {name}";
                double before = finished;
                var progress = new Progress<double>(share =>
                    _progress.Value = (int)Math.Clamp((before + share * video.Seconds) / total * 100, 0, 100));

                try
                {
                    var (newPath, size) = await Task.Run(
                        () => VideoCompressor.CompressAsync(video, _scannedRoot, library, encoder, fast, progress, token), token);
                    saved += video.Size - size;
                    done++;
                    MarkDone(video, newPath, size);
                    Log(logPath, video, convert ? "converted to mp4" : "compressed", size, "");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    var failure = new CompressFailure(video, Explain(ex), ex.Message);
                    failures.Add(failure);
                    MarkFailed(failure);
                    Log(logPath, video, failure.Reason, video.Size, failure.Detail);
                }

                finished += video.Seconds;
            }
        });

        return (done, saved, cancelled, failures);
    }

    private static string Explain(Exception ex) => ex.Message switch
    {
        var m when m.Contains("not smaller") => "Already efficient: the new copy was not smaller",
        var m when m.Contains("does not match") => "The new copy lost length or sound, so it was discarded",
        var m when m.Contains("disk space") => "Not enough free disk space",
        var m when m.Contains("already holds") => "An original with this name is already in _originals",
        var m when m.Contains("already exists") => "Another file with the new name already exists",
        var m when m.StartsWith("ffmpeg failed", StringComparison.Ordinal) => "The encoder failed on this video",
        _ => "Could not be processed",
    };

    private static void Log(string path, VideoInfo video, string result, long sizeAfter, string detail)
    {
        static string Csv(string value) => $"\"{value.Replace("\"", "\"\"")}\"";

        string line = string.Join(';',
            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            Csv(video.Path), Csv(result), video.Size, sizeAfter, Csv(detail)) + Environment.NewLine;

        // The second file takes the lines while the log is locked, e.g. open in Excel.
        foreach (string target in new[] { path, Path.ChangeExtension(path, null) + " (2).csv" })
        {
            try
            {
                if (!File.Exists(target))
                {
                    File.WriteAllText(target, $"date;file;result;bytes before;bytes after;detail{Environment.NewLine}", new UTF8Encoding(true));
                }

                File.AppendAllText(target, line);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The log is best-effort: it must never stop the run.
            }
        }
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

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    private void MarkDone(VideoInfo video, string newPath, long newSize)
    {
        foreach (DataRow row in _table.Rows)
        {
            if (Video(row) == video)
            {
                _videos[(int)row[Index]] = video with { Path = newPath, State = VideoState.AlreadySmall, EstimatedSize = video.Size };
                row["File"] = Path.GetRelativePath(_scannedRoot, newPath);
                row[Checked] = false;
                row["Estimated MB"] = Megabytes(newSize);
                row["Status"] = video.State == VideoState.Convert ? "converted to mp4" : $"done, was {Megabytes(video.Size)} MB";
                break;
            }
        }

        UpdateTotals();
    }

    private async Task RunBusyAsync(Func<CancellationToken, Task> work)
    {
        _cancellation = new CancellationTokenSource();
        SetBusy(true);
        _ = SetThreadExecutionState(KeepAwake); // an idle PC would otherwise go to standby mid-run
        try
        {
            await work(_cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            _lblStatus.Text = "Cancelled.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(DialogOwner, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _cancellation.Dispose();
            _cancellation = null;
            _progress.Value = 0;
            _ = SetThreadExecutionState(AllowSleep);
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _btnSelect.Enabled = _btnScan.Enabled = _txtFolder.Enabled = _numMbps.Enabled = _chkSubfolders.Enabled = !busy;
        _btnCheckConvert.Enabled = _btnCheckAll.Enabled = _btnUncheckAll.Enabled = _btnCheckSelected.Enabled = _chkFast.Enabled = !busy;
        _btnClearFilters.Enabled = _filters.Enabled = !busy;
        if (_grid.Columns[Checked] is { } check)
        {
            check.ReadOnly = busy; // the grid itself stays usable, to sort and play videos meanwhile
        }
        _btnCancel.Enabled = busy;
        _btnCompress.Enabled = !busy && _table.Columns.Count > 0 && CheckedVideos().Count > 0;
    }

    private VideoInfo VideoAt(int rowIndex) => Video(((DataRowView)_grid.Rows[rowIndex].DataBoundItem!).Row);

    private void Play(int rowIndex)
    {
        if (rowIndex >= 0)
        {
            VideoMenu.Play(VideoAt(rowIndex).Path);
        }
    }

    private static double Megabytes(long bytes) => Math.Round(bytes / 1048576.0, 1);

    private static string Gigabytes(long bytes) => $"{bytes / 1073741824.0:N1} GB";
}
