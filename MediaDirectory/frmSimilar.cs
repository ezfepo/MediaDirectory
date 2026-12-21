namespace MediaDirectory;

/// <summary>Finds lesser copies of pictures (resizes, WhatsApp versions, turned or mirrored) and sets them aside.</summary>
internal sealed class frmSimilar : Form
{
    private readonly TextBox _txtFolder = new() { Dock = DockStyle.Fill };
    private readonly Button _btnBrowse = new() { Text = "Browse...", AutoSize = true };
    private readonly NumericUpDown _numDistance = new() { Minimum = 0, Maximum = 20, Value = SimilarityRules.DefaultMaxDistance, Width = 60 };
    private readonly NumericUpDown _numDifference = new() { Minimum = 5, Maximum = 90, Value = (decimal)(SimilarityRules.DefaultMinDifference * 100), Width = 60 };
    private readonly CheckBox _chkVideos = new() { Text = "Also look for near duplicate videos (needs ffmpeg; slower)", AutoSize = true };
    private readonly Button _btnRun = new() { Text = "Find near duplicates", AutoSize = true };
    private readonly Button _btnCancel = new() { Text = "Cancel", AutoSize = true, Enabled = false };
    private readonly Label _lblStatus = new() { Dock = DockStyle.Fill, AutoEllipsis = true };
    private readonly FolderBrowserDialog _folderDialog = new();
    private readonly AppSettings? _settings;
    private readonly Action? _save;
    private bool _loading;
    private CancellationTokenSource? _cancellation;

    /// <param name="settings">Where the options come from and go back to, when the window is part of the main one.</param>
    public frmSimilar(string folder, AppSettings? settings = null, Action? save = null)
    {
        _settings = settings;
        _save = save;
        Text = "Near duplicates";
        ClientSize = new Size(760, 250);
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;

        _txtFolder.Text = folder;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 7, Padding = new Padding(10) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.Controls.Add(_txtFolder, 0, 0);
        layout.Controls.Add(_btnBrowse, 1, 0);

        var info = new Label
        {
            AutoSize = true,
            Text = "Finds pictures that look like another one but differ by at least the given amount in size or dimensions " +
                   "(for example the WhatsApp version of a camera photo, even turned or mirrored). " +
                   "Shots of one burst (same dimensions, consecutive numbers or taken seconds apart) and nearly plain pictures " +
                   "(black, blank) are never copies.",
            MaximumSize = new Size(730, 0),
        };
        layout.Controls.Add(info, 0, 1);
        layout.SetColumnSpan(info, 2);

        var options = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        options.Controls.Add(new Label { Text = "Max. hash distance (0-20):", AutoSize = true, Margin = new Padding(0, 6, 3, 0) });
        options.Controls.Add(_numDistance);
        options.Controls.Add(new Label { Text = "Min. difference (%):", AutoSize = true, Margin = new Padding(12, 6, 3, 0) });
        options.Controls.Add(_numDifference);
        layout.Controls.Add(options, 0, 2);
        layout.SetColumnSpan(options, 2);

        var note = new Label
        {
            AutoSize = true,
            Text = "Nothing is moved until you review the matches. Files in reviewed day folders (a description after the date) are always kept.",
            MaximumSize = new Size(730, 0),
        };
        layout.Controls.Add(note, 0, 3);
        layout.SetColumnSpan(note, 2);

        layout.Controls.Add(_chkVideos, 0, 4);
        layout.SetColumnSpan(_chkVideos, 2);

        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        buttons.Controls.Add(_btnRun);
        buttons.Controls.Add(_btnCancel);
        layout.Controls.Add(buttons, 0, 5);
        layout.SetColumnSpan(buttons, 2);

        layout.Controls.Add(_lblStatus, 0, 6);
        layout.SetColumnSpan(_lblStatus, 2);
        Controls.Add(layout);
        AcceptButton = _btnRun;

        // The texts wrap differently with each display scale, so the height comes from the content once the window
        // is scaled; a fixed height cut off the buttons at 125-150%.
        Load += (_, _) => ClientSize = new Size(ClientSize.Width, layout.GetPreferredSize(new Size(ClientSize.Width, 0)).Height);

        _btnBrowse.Click += (_, _) =>
        {
            if (_folderDialog.ShowDialog(DialogOwner) == DialogResult.OK)
            {
                _txtFolder.Text = _folderDialog.SelectedPath;
            }
        };
        _btnCancel.Click += (_, _) => _cancellation?.Cancel();
        _btnRun.Click += async (_, _) => await RunAsync();
        ApplySettings();
        _numDistance.ValueChanged += (_, _) => Store(s => s.NearDuplicateMaxDistance = (int)_numDistance.Value);
        _numDifference.ValueChanged += (_, _) => Store(s => s.NearDuplicateMinDifferencePercent = (int)_numDifference.Value);
        _chkVideos.CheckedChanged += (_, _) => Store(s => s.NearDuplicateVideos = _chkVideos.Checked);
        VisibleChanged += (_, _) =>
        {
            if (Visible)
            {
                ApplySettings();
            }
        };
        FormClosing += (_, e) =>
        {
            if (_cancellation is not null)
            {
                e.Cancel = true; // still running: cancel first
            }
        };
    }

    /// <summary>True while a search runs; the main window does not close then.</summary>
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
        _numDistance.Value = _settings.NearDuplicateMaxDistance;
        _numDifference.Value = _settings.NearDuplicateMinDifferencePercent;
        _chkVideos.Checked = _settings.NearDuplicateVideos;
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

    private async Task RunAsync()
    {
        string folder = _txtFolder.Text.Trim();
        if (!Directory.Exists(folder))
        {
            MessageBox.Show(DialogOwner, "Please select a valid folder first.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var options = new SimilarOptions(folder, MoveCopies: false, (int)_numDistance.Value, (double)_numDifference.Value / 100);
        var progress = new Progress<string>(message => _lblStatus.Text = message);
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        SetBusy(true);

        try
        {
            SimilarSummary summary = await Task.Run(() => SimilarFinder.RunAsync(options, progress, cancellation.Token));
            List<SimilarCandidate> candidates = [.. summary.Matches.Select(SimilarCandidate.From)];
            string text = $"Pictures read: {summary.ImagesScanned}, lesser copies: {summary.Matches.Count}.";
            if (summary.Matches.Count > 0)
            {
                SimilarFinder.WriteReport(folder, summary.Matches);
            }

            if (_chkVideos.Checked)
            {
                if (VideoCompressor.IsToolAvailable())
                {
                    VideoSimilarSummary videos = await VideoSimilarity.RunAsync(
                        new VideoSimilarOptions(folder, MoveCopies: false, MinDifference: options.MinDifference), progress, cancellation.Token);
                    candidates.AddRange(videos.Matches.Select(SimilarCandidate.From));
                    text += $" Videos read: {videos.VideosScanned}, lesser copies: {videos.Matches.Count}.";
                    if (videos.Matches.Count > 0)
                    {
                        VideoSimilarity.WriteReport(folder, videos.Matches);
                    }
                }
                else
                {
                    text += " Videos skipped: ffmpeg was not found.";
                }
            }

            if (summary.Unreadable > 0)
            {
                text += $" Unreadable: {summary.Unreadable}.";
            }

            _lblStatus.Text = text;
            if (candidates.Count > 0)
            {
                using var review = new frmSimilarReview(folder, candidates) { Icon = Icon };
                review.ShowDialog(DialogOwner);
            }
        }
        catch (OperationCanceledException)
        {
            _lblStatus.Text = "Cancelled.";
        }
        catch (Exception ex)
        {
            _lblStatus.Text = "Error.";
            MessageBox.Show(DialogOwner, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _cancellation = null;
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
        _btnRun.Enabled = _btnBrowse.Enabled = _txtFolder.Enabled = !busy;
        _numDistance.Enabled = _numDifference.Enabled = _chkVideos.Enabled = !busy;
        _btnCancel.Enabled = busy;
    }
}
