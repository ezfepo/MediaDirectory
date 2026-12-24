namespace MediaDirectory;

/// <summary>The "Settings" section: the library and the defaults of the other sections. Every change is saved at once.</summary>
internal sealed class SettingsView : UserControl
{
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly TextBox _library = new() { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 8, 0) };
    private readonly Button _browse = Theme.SecondaryButton("Browse...");
    private readonly Label _libraryWarning = new() { AutoSize = true, ForeColor = Theme.Warning, Font = Theme.Small, Visible = false };
    private readonly CheckBox _remember = new() { Text = $"Remember the last {AppSettings.MaxRecentFolders} folders", AutoSize = true };
    private readonly Button _clearRecent = Theme.SecondaryButton("Clear the list");
    private readonly NumericUpDown _distance = Number(AppSettings.MinDistance, AppSettings.MaxDistance, 0, 1);
    private readonly NumericUpDown _difference = Number(AppSettings.MinDifferencePercent, AppSettings.MaxDifferencePercent, 0, 1);
    private readonly ComboBox _media = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120, Anchor = AnchorStyles.Right };
    private readonly LinkLabel _resetNear = new() { Text = "Reset to the defaults", AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
    private readonly NumericUpDown _mbps = Number((decimal)AppSettings.MinMbps, (decimal)AppSettings.MaxMbps, 1, 0.5m);
    private readonly CheckBox _fast = new() { Text = "Fast mode (quicker, slightly lower quality)", AutoSize = true };
    private readonly Label _ffmpeg = new() { AutoSize = true, Font = Theme.Small, Margin = new Padding(0, 6, 12, 0) };
    private readonly Label _ffmpegAdvice = Theme.MutedLabel("", Theme.Small);
    private readonly LinkLabel _checkFfmpeg = new() { Text = "Check again", AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
    private readonly Label _contrastNote = new()
    {
        Text = "A Windows contrast theme is on, so its colours are used (Settings › Accessibility › Contrast themes).",
        AutoSize = true,
        Font = Theme.Small,
        ForeColor = Theme.Warning,
        Visible = false,
        Margin = new Padding(0, 4, 0, 0),
    };
    private readonly ComboBox _appearance = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160, Anchor = AnchorStyles.Right };
    private readonly FolderBrowserDialog _dialog = new();
    private bool _loading;

    public SettingsView(AppSettings settings, Action save)
    {
        _settings = settings;
        _save = save;
        Dock = DockStyle.Fill;
        BackColor = Theme.Content;
        Font = Theme.Body;

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(36, 28, 36, 20), AutoScroll = true };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        Label title = Theme.TitleLabel("Settings");
        title.Margin = new Padding(0, 0, 0, 18);
        root.Controls.Add(title, 0, 0);
        root.SetColumnSpan(title, 2);

        var left = Column(new Padding(0, 0, 8, 0));
        var right = Column(new Padding(8, 0, 0, 0));
        root.Controls.Add(left, 0, 1);
        root.Controls.Add(right, 1, 1);
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var library = new Card();
        library.AddRow(Theme.HeadingLabel("Library"));
        library.AddRow(Row(_library, _browse));
        library.AddRow(_libraryWarning);
        library.AddRow(Theme.MutedLabel("New files are checked against it for exact duplicates. Its caches are kept in its root folder.", Theme.Small));
        left.Controls.Add(library);

        var look = new Card();
        look.AddRow(Theme.HeadingLabel("Appearance"));
        _appearance.Items.AddRange(["Same as Windows", "Light", "Dark"]); // in the order of Appearance
        look.AddRow(Row(new Label { Text = "Mode", AutoSize = true, Anchor = AnchorStyles.Left }, _appearance));
        look.AddRow(Theme.MutedLabel("Same as Windows follows Settings › Personalization › Colors, also when it changes.", Theme.Small));
        look.AddRow(_contrastNote);
        left.Controls.Add(look);

        var sorting = new Card();
        sorting.AddRow(Theme.HeadingLabel("Sort new files"));
        sorting.AddRow(Row(_remember, _clearRecent, stretchFirst: false));
        left.Controls.Add(sorting);

        var near = new Card();
        near.AddRow(Theme.HeadingLabel("Near duplicates"));
        near.AddRow(Row(new Label { Text = "Max. hash distance (0-20)", AutoSize = true, Anchor = AnchorStyles.Left }, _distance));
        near.AddRow(Row(new Label { Text = "Min. difference in size or dimensions (%)", AutoSize = true, Anchor = AnchorStyles.Left }, _difference));
        _media.Items.AddRange([.. Enum.GetNames<NearDuplicateMedia>()]);
        near.AddRow(Row(new Label { Text = "Look at", AutoSize = true, Anchor = AnchorStyles.Left }, _media));
        near.AddRow(Theme.MutedLabel("Videos need ffmpeg and take longer.", Theme.Small));
        near.AddRow(_resetNear);
        right.Controls.Add(near);

        var videos = new Card();
        videos.AddRow(Theme.HeadingLabel("Compress videos"));
        videos.AddRow(Row(new Label { Text = "1080p target (Mbps)", AutoSize = true, Anchor = AnchorStyles.Left }, _mbps));
        videos.AddRow(_fast);
        videos.AddRow(Row(_ffmpeg, _checkFfmpeg, stretchFirst: false));
        right.Controls.Add(videos);

        var about = new Card();
        about.AddRow(Theme.HeadingLabel("About"));
        about.AddRow(Theme.MutedLabel(AboutInfo.Line(AboutInfo.Version, AboutInfo.Built, Environment.Version), Theme.Small));
        about.AddRow(Theme.MutedLabel($"Settings, the folder index and the operation lock are kept in {AppSettings.Folder}.", Theme.Small));
        about.AddRow(_ffmpegAdvice);
        var openFolder = new LinkLabel { Text = "Open the settings folder", AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
        openFolder.LinkClicked += (_, _) => OpenSettingsFolder();
        about.AddRow(openFolder);
        right.Controls.Add(about);

        Controls.Add(root);
        LoadValues();

        _library.Validated += (_, _) => SetLibrary(_library.Text);
        _browse.Click += (_, _) => BrowseLibrary();
        _remember.CheckedChanged += (_, _) => Store(() => _settings.RememberRecentFolders = _remember.Checked);
        _clearRecent.Click += (_, _) => Store(() => _settings.RecentFolders.Clear());
        _distance.ValueChanged += (_, _) => Store(() => _settings.NearDuplicateMaxDistance = (int)_distance.Value);
        _difference.ValueChanged += (_, _) => Store(() => _settings.NearDuplicateMinDifferencePercent = (int)_difference.Value);
        _media.SelectedIndexChanged += (_, _) => Store(() => _settings.NearDuplicateMedia = (NearDuplicateMedia)Math.Max(0, _media.SelectedIndex));
        _resetNear.LinkClicked += (_, _) =>
        {
            var defaults = new AppSettings();
            _settings.NearDuplicateMaxDistance = defaults.NearDuplicateMaxDistance;
            _settings.NearDuplicateMinDifferencePercent = defaults.NearDuplicateMinDifferencePercent;
            _settings.NearDuplicateMedia = defaults.NearDuplicateMedia;
            _save();
            LoadValues();
        };
        _mbps.ValueChanged += (_, _) => Store(() => _settings.VideoTargetMbps = (double)_mbps.Value);
        _fast.CheckedChanged += (_, _) => Store(() => _settings.VideoFastMode = _fast.Checked);
        _appearance.SelectedIndexChanged += (_, _) =>
        {
            if (!_loading)
            {
                _settings.Appearance = (Appearance)Math.Max(0, _appearance.SelectedIndex);
                _save();
                AppearanceChanged?.Invoke(this, EventArgs.Empty);
            }
        };
        _checkFfmpeg.LinkClicked += async (_, _) => await CheckFfmpegAsync();
        VisibleChanged += async (_, _) =>
        {
            if (Visible)
            {
                LoadValues();
                await CheckFfmpegAsync();
            }
        };
    }

    /// <summary>Raised when the library changes, and when the recent folders are cleared.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised when the person picks another look.</summary>
    public event EventHandler? AppearanceChanged;

    /// <summary>Shows the stored values, which the other sections may have changed.</summary>
    public void LoadValues()
    {
        _loading = true;
        _library.Text = _settings.LibraryPath;
        _libraryWarning.Text = "This folder does not exist.";
        _libraryWarning.Visible = _settings.LibraryPath.Length > 0 && !Directory.Exists(_settings.LibraryPath);
        _remember.Checked = _settings.RememberRecentFolders;
        _distance.Value = _settings.NearDuplicateMaxDistance;
        _difference.Value = _settings.NearDuplicateMinDifferencePercent;
        _media.SelectedIndex = (int)_settings.NearDuplicateMedia;
        _mbps.Value = (decimal)_settings.VideoTargetMbps;
        _fast.Checked = _settings.VideoFastMode;
        _appearance.SelectedIndex = (int)_settings.Appearance;
        _contrastNote.Visible = Theme.HighContrast;
        _loading = false;
    }

    private static NumericUpDown Number(decimal minimum, decimal maximum, int decimals, decimal increment) =>
        new()
        {
            Minimum = minimum,
            Maximum = maximum,
            DecimalPlaces = decimals,
            Increment = increment,
            Width = 72,
            Anchor = AnchorStyles.Right,
            TextAlign = HorizontalAlignment.Right,
        };

    private static TableLayoutPanel Column(Padding margin)
    {
        var column = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoSize = true, Margin = margin };
        column.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return column;
    }

    /// <summary>Two controls on one line; the first takes the spare width unless <paramref name="stretchFirst"/> is false.</summary>
    private static TableLayoutPanel Row(Control first, Control second, bool stretchFirst = true)
    {
        var row = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = new Padding(0, 2, 0, 2) };
        row.ColumnStyles.Add(stretchFirst ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.Controls.Add(first, 0, 0);
        row.Controls.Add(second, 1, 0);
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
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void SetLibrary(string path)
    {
        path = path.Trim();
        if (_loading || string.Equals(path, _settings.LibraryPath, StringComparison.Ordinal))
        {
            return;
        }

        Store(() => _settings.LibraryPath = path);
        LoadValues();
    }

    private void BrowseLibrary()
    {
        if (Directory.Exists(_settings.LibraryPath))
        {
            _dialog.InitialDirectory = _settings.LibraryPath;
        }

        if (_dialog.ShowDialog(FindForm()) == DialogResult.OK)
        {
            SetLibrary(_dialog.SelectedPath);
        }
    }

    private void OpenSettingsFolder()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Folder);
            System.Diagnostics.Process.Start("explorer.exe", $"\"{AppSettings.Folder}\"")?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(FindForm(), ex.Message, "Media Directory", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private async Task CheckFfmpegAsync()
    {
        _ffmpeg.ForeColor = Theme.Muted;
        _ffmpeg.Text = "Looking for ffmpeg...";
        _checkFfmpeg.Enabled = false;
        (bool found, string? version, string? path) = await Task.Run(() =>
        {
            FfmpegInstaller.RefreshPath();
            bool available = VideoCompressor.IsToolAvailable();
            return (available, available ? AboutInfo.ReadFfmpegVersion() : null, AboutInfo.FindFfmpeg(Environment.GetEnvironmentVariable("Path")));
        });
        _ffmpeg.ForeColor = found ? Theme.Good : Theme.Warning;
        _ffmpeg.Text = !found ? "ffmpeg not found: Compress videos offers to install it"
            : version is null ? "ffmpeg found" : $"ffmpeg {version} found";
        _ffmpegAdvice.Text = AboutInfo.FfmpegAdvice(found ? path : null);
        _checkFfmpeg.Enabled = true;
    }
}
