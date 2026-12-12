using System.Data;
using System.Diagnostics;

namespace PictureDirectory;

/// <summary>Lists the videos of a folder with their possible savings and compresses the checked ones.</summary>
internal sealed class frmCompress : Form
{
    private const string Checked = "Compress";
    private const string Index = "Index";

    private readonly TextBox _txtFolder = new() { Width = 520 };
    private readonly Button _btnSelect = new() { Text = "Select", AutoSize = true };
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
    private readonly Button _btnCheckAll = new() { Text = "Check all candidates", AutoSize = true };
    private readonly Button _btnUncheckAll = new() { Text = "Uncheck all", AutoSize = true };
    private readonly Button _btnCheckSelected = new() { Text = "Check selected rows", AutoSize = true };
    private readonly Button _btnCompress = new() { Text = "Compress checked", AutoSize = true, Enabled = false };
    private readonly Button _btnCancel = new() { Text = "Cancel", AutoSize = true, Enabled = false };
    private readonly Label _lblTotals = new() { AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(6) };
    private readonly Label _lblSpace = new() { AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(6, 0, 6, 6) };
    private readonly Label _lblStatus = new() { Dock = DockStyle.Bottom, Height = 24, AutoEllipsis = true, Padding = new Padding(6, 0, 0, 0) };
    private readonly ProgressBar _progress = new() { Dock = DockStyle.Bottom, Height = 14 };

    private readonly string _libraryRoot;
    private List<VideoInfo> _videos = [];
    private DataTable _table = new();
    private string _scannedRoot = "";
    private CancellationTokenSource? _cancellation;

    public frmCompress(string folder, string libraryRoot)
    {
        _libraryRoot = libraryRoot;
        _txtFolder.Text = folder;

        Text = "Compress videos";
        ClientSize = new Size(1150, 620);
        MinimumSize = new Size(800, 400);
        StartPosition = FormStartPosition.CenterParent;

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(3) };
        var lblMbps = new Label { Text = "1080p target (Mbps)", AutoSize = true, Padding = new Padding(12, 6, 0, 0) };
        top.Controls.AddRange([_btnSelect, _txtFolder, _chkSubfolders, lblMbps, _numMbps, _btnScan]);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(3) };
        actions.Controls.AddRange([_btnCheckAll, _btnUncheckAll, _btnCheckSelected, _chkFast, _btnCompress, _btnCancel]);

        _lblSpace.Font = new Font(Font, FontStyle.Bold);
        Controls.AddRange([_grid, top, _lblTotals, _lblSpace, actions, _lblStatus, _progress]);
        Activated += (_, _) => UpdateTotals(); // free space may have changed, e.g. after deleting _originals

        _btnSelect.Click += (_, _) => SelectFolder();
        _btnScan.Click += async (_, _) => await ScanAsync();
        _btnCheckAll.Click += (_, _) => SetChecked(row => Video(row).State == VideoState.Candidate, true);
        _btnUncheckAll.Click += (_, _) => SetChecked(_ => true, false);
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

    private void SelectFolder()
    {
        using var dialog = new FolderBrowserDialog { ShowNewFolderButton = false, SelectedPath = _txtFolder.Text };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _txtFolder.Text = dialog.SelectedPath;
        }
    }

    private async Task ScanAsync()
    {
        string root = _txtFolder.Text.Trim();
        if (!Directory.Exists(root))
        {
            MessageBox.Show(this, "Please select a valid directory first.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (!VideoCompressor.IsToolAvailable())
        {
            MessageBox.Show(this, "ffmpeg is required and was not found. Install it (for example: winget install Gyan.FFmpeg) and restart the app.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
            _lblStatus.Text = $"{_videos.Count} videos, {_videos.Count(v => v.State == VideoState.Candidate)} worth compressing. Double-click a row to play it.";
        });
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
                    _ => "unreadable",
                },
                i);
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
        _grid.Columns[Index]!.Visible = false;
        UpdateTotals();
    }

    private VideoInfo Video(DataRow row) => _videos[(int)row[Index]];

    private void SetChecked(Func<DataRow, bool> filter, bool value)
    {
        foreach (DataRow row in _table.Rows)
        {
            if (filter(row))
            {
                row[Checked] = value;
            }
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
            row[Checked] = Video(row).State == VideoState.Candidate;
        }

        UpdateTotals();
    }

    private List<VideoInfo> CheckedVideos() =>
        _table.DefaultView.Cast<DataRowView>()
            .Where(r => r.Row[Checked] is true && Video(r.Row).State == VideoState.Candidate)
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

        string question =
            $"Compress {selected.Count} videos?{Environment.NewLine}{Environment.NewLine}" +
            $"Each original is moved to {VideoCompressor.OriginalsFolder} inside {_scannedRoot} and the smaller copy takes its place. " +
            "Nothing is deleted: disk space is freed only when you delete that folder yourself.";
        if (FreeSpace() is { } free && free < VideoCompressor.RequiredSpace(selected))
        {
            question += $"{Environment.NewLine}{Environment.NewLine}There is probably not enough free space for all of them: " +
                        "videos that no longer fit will be left as they are.";
        }
        if (MessageBox.Show(this, question, Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
        {
            return;
        }

        // Record compressed originals where the duplicate check will read them.
        string library = _libraryRoot.Length > 0 && Directory.Exists(_libraryRoot) ? Path.GetFullPath(_libraryRoot) : _scannedRoot;
        bool fast = _chkFast.Checked;
        int done = 0;
        long saved = 0;
        List<string> failures = [];

        await RunBusyAsync(async token =>
        {
            string encoder = VideoCompressor.PickEncoder();
            double total = selected.Sum(v => v.Seconds);
            double finished = 0;

            foreach (VideoInfo video in selected)
            {
                token.ThrowIfCancellationRequested();
                string name = Path.GetFileName(video.Path);
                _lblStatus.Text = $"Compressing {done + failures.Count + 1} of {selected.Count} ({encoder}{(fast ? ", fast" : "")}): {name}";
                double before = finished;
                var progress = new Progress<double>(share =>
                    _progress.Value = (int)Math.Clamp((before + share * video.Seconds) / total * 100, 0, 100));

                try
                {
                    var (_, size) = await Task.Run(
                        () => VideoCompressor.CompressAsync(video, _scannedRoot, library, encoder, fast, progress, token), token);
                    saved += video.Size - size;
                    done++;
                    MarkDone(video, size);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failures.Add($"{name}: {ex.Message}");
                }

                finished += video.Seconds;
            }
        });

        string summary = $"Compressed: {done} of {selected.Count}. Saved {Gigabytes(saved)} once {VideoCompressor.OriginalsFolder} is deleted.";
        if (failures.Count > 0)
        {
            summary += $"{Environment.NewLine}{Environment.NewLine}Not compressed ({failures.Count}):{Environment.NewLine}" +
                       string.Join(Environment.NewLine, failures.Take(15));
        }

        _lblStatus.Text = summary.Split(Environment.NewLine)[0];
        MessageBox.Show(this, summary, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void MarkDone(VideoInfo video, long newSize)
    {
        foreach (DataRow row in _table.Rows)
        {
            if (Video(row) == video)
            {
                _videos[(int)row[Index]] = video with { State = VideoState.AlreadySmall, EstimatedSize = video.Size };
                row[Checked] = false;
                row["Estimated MB"] = Megabytes(newSize);
                row["Status"] = $"done, was {Megabytes(video.Size)} MB";
                break;
            }
        }

        UpdateTotals();
    }

    private async Task RunBusyAsync(Func<CancellationToken, Task> work)
    {
        _cancellation = new CancellationTokenSource();
        SetBusy(true);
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
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _cancellation.Dispose();
            _cancellation = null;
            _progress.Value = 0;
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _btnSelect.Enabled = _btnScan.Enabled = _txtFolder.Enabled = _numMbps.Enabled = _chkSubfolders.Enabled = !busy;
        _btnCheckAll.Enabled = _btnUncheckAll.Enabled = _btnCheckSelected.Enabled = _grid.Enabled = _chkFast.Enabled = !busy;
        _btnCancel.Enabled = busy;
        _btnCompress.Enabled = !busy && _table.Columns.Count > 0 && CheckedVideos().Count > 0;
    }

    private void Play(int rowIndex)
    {
        if (rowIndex < 0)
        {
            return;
        }

        string path = _videos[(int)((DataRowView)_grid.Rows[rowIndex].DataBoundItem!).Row[Index]].Path;
        if (File.Exists(path))
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
    }

    private static double Megabytes(long bytes) => Math.Round(bytes / 1048576.0, 1);

    private static string Gigabytes(long bytes) => $"{bytes / 1073741824.0:N1} GB";
}
