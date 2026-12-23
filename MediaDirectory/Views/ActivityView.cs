using System.Data;
using System.Diagnostics;
using System.Globalization;

namespace MediaDirectory;

/// <summary>
/// The "Activity log" section: what Media Directory did, read from the logs it leaves in each folder. One line per run,
/// the newest first; the files of the chosen run next to it; "Find a file" searches every log. It only reads.
/// </summary>
internal sealed class ActivityView : UserControl, IShortcutPage
{
    private const string Product = "Media Directory";

    private readonly AppSettings _settings;
    private readonly Action _save;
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
    private readonly FlowLayoutPanel _filters = new() { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
    private readonly Dictionary<string, LinkLabel> _filterLinks = [];
    private readonly TextBox _find = new() { Width = 220, Margin = new Padding(8, 0, 0, 0), PlaceholderText = "file name" };
    private readonly DataGridView _runs = Grid("Runs");
    private readonly DataGridView _files = Grid("Files of the chosen run");
    private readonly Label _runTitle = new() { AutoSize = true, Font = Theme.Heading, ForeColor = Theme.Text, Margin = new Padding(0, 0, 0, 2) };
    private readonly Label _runSummary = new() { AutoSize = true, Dock = DockStyle.Fill, Font = Theme.Small, ForeColor = Theme.Muted, Margin = new Padding(0, 0, 0, 6) };
    private readonly Button _openLog = Theme.SecondaryButton("Open the log");
    private readonly Button _showLog = Theme.SecondaryButton("Show in folder");
    private readonly Label _status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Muted, Font = Theme.Small };
    private readonly System.Windows.Forms.Timer _findTimer = new() { Interval = 300 };
    private readonly FolderBrowserDialog _dialog = new();

    private List<ActivityRun> _all = [];
    private List<ActivityRun> _shown = [];
    private Dictionary<ActivityRun, List<ActivityEntry>> _matches = [];
    private List<ActivityEntry> _rows = [];
    private ActivityKind? _kind;
    private string _root = "";
    private bool _busy;
    private bool _loaded;

    public ActivityView(AppSettings settings, Action save)
    {
        _settings = settings;
        _save = save;
        Dock = DockStyle.Fill;
        BackColor = Theme.Content;
        Font = Theme.Body;

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(36, 28, 36, 20) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(Theme.TitleLabel("Activity log"));
        Label intro = Theme.MutedLabel("What Media Directory did, read from the logs it keeps in each folder. Nothing here changes any file.");
        intro.Margin = new Padding(0, 0, 0, 14);
        root.Controls.Add(intro);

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

        var filterRow = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 8) };
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        filterRow.Controls.Add(_filters, 0, 0);
        filterRow.Controls.Add(new Label { Text = "Find a file", AutoSize = true, ForeColor = Theme.Muted, Anchor = AnchorStyles.Right }, 1, 0);
        _find.Anchor = AnchorStyles.Right;
        filterRow.Controls.Add(_find, 2, 0);
        root.Controls.Add(filterRow);

        _runs.Columns.Add(new DataGridViewTextBoxColumn { Name = "When", HeaderText = "When", DataPropertyName = "When", AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells });
        _runs.Columns.Add(new DataGridViewTextBoxColumn { Name = "What", HeaderText = "What", DataPropertyName = "What", AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells });
        _runs.Columns.Add(new DataGridViewTextBoxColumn { Name = "Folder", HeaderText = "Folder", DataPropertyName = "Folder", AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells });
        _runs.Columns.Add(new DataGridViewTextBoxColumn { Name = "Summary", HeaderText = "Summary", DataPropertyName = "Summary", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
        _runs.SelectionChanged += (_, _) => ShowRun();

        _files.Columns.Add(new DataGridViewTextBoxColumn { Name = "File", HeaderText = "File", DataPropertyName = "File", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 40 });
        _files.Columns.Add(new DataGridViewTextBoxColumn { Name = "To", HeaderText = "Went to", DataPropertyName = "To", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 30 });
        _files.Columns.Add(new DataGridViewTextBoxColumn { Name = "Why", HeaderText = "Why", DataPropertyName = "Why", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 30 });
        _files.Columns["File"]!.DefaultCellStyle.Font = Theme.Mono;
        _files.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.ColumnIndex == 0 && RowAt(e.RowIndex) is { } entry)
            {
                e.ToolTipText = entry.Path ?? entry.File; // the whole path where the name alone is shown
            }
        };
        // Right-click and double-click work on files that are still where the log says.
        FileMenu.Attach(_files, row => RowAt(row)?.Path is { } path && File.Exists(path) ? path : null);

        var runsCard = new Card { AutoSize = false, Dock = DockStyle.Fill, Padding = new Padding(4), Margin = new Padding(0, 0, 8, 0) };
        runsCard.AddRow(_runs);
        runsCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var detailCard = new Card { AutoSize = false, Dock = DockStyle.Fill, Padding = new Padding(14, 10, 14, 10), Margin = new Padding(8, 0, 0, 0) };
        detailCard.AddRow(_runTitle);
        detailCard.AddRow(_runSummary);
        detailCard.AddRow(_files);
        var detailButtons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
        _showLog.Margin = new Padding(8, 0, 0, 0);
        detailButtons.Controls.AddRange([_openLog, _showLog]);
        detailCard.AddRow(detailButtons);
        detailCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        detailCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        detailCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        detailCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56)); // the summaries are what is read first
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.Controls.Add(runsCard, 0, 0);
        body.Controls.Add(detailCard, 1, 0);
        root.Controls.Add(body);

        root.Controls.Add(Theme.Line(Theme.Border));
        _status.Margin = new Padding(0, 8, 0, 0);
        _status.Height = 28;
        root.Controls.Add(_status);
        for (int i = 0; i < root.Controls.Count; i++)
        {
            root.RowStyles.Add(root.Controls[i] == body ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
        }

        Controls.Add(root);

        _browse.Click += async (_, _) => await BrowseAsync();
        _look.Click += async (_, _) => await LookAsync();
        _folder.SelectedIndexChanged += async (_, _) => await LookAsync();
        _find.TextChanged += (_, _) =>
        {
            _findTimer.Stop();
            _findTimer.Start(); // search once typing pauses
        };
        _findTimer.Tick += (_, _) =>
        {
            _findTimer.Stop();
            ShowRuns();
        };
        _openLog.Click += (_, _) => OpenLog();
        _showLog.Click += (_, _) =>
        {
            if (SelectedRun() is { } run)
            {
                FileMenu.ShowInFolder(run.LogPath);
            }
        };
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
        Disposed += (_, _) => _findTimer.Dispose();

        _folder.Text = settings.ActivityFolder.Length > 0 ? settings.ActivityFolder : settings.LibraryPath;
        ShowRuns();
    }

    /// <summary>Never busy in a way that matters: it only reads.</summary>
    public bool IsBusy => false;

    public void FocusFind()
    {
        _find.Focus();
        _find.SelectAll();
    }

    public bool ReadAgain()
    {
        _ = LookAsync();
        return true;
    }

    public bool CancelRunning() => false;

    /// <summary>The button Enter presses: "Look again".</summary>
    public Button? RunButton => _busy ? null : _look;

    /// <summary>The folders offered: the library, the last one looked at, the recent ones.</summary>
    public void RefreshFolders()
    {
        string text = _folder.Text;
        _folder.Items.Clear();
        _folder.Items.AddRange([.. new[] { _settings.LibraryPath, _settings.ActivityFolder }
            .Concat(_settings.RecentFolders)
            .Where(f => f.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)]);
        _folder.Text = text;
    }

    private static DataGridView Grid(string name) => new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        RowHeadersVisible = false,
        MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoGenerateColumns = false,
        BorderStyle = BorderStyle.None,
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
        AccessibleName = name,
        Margin = Padding.Empty,
    };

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

    /// <summary>Reads every log under the folder in the box.</summary>
    private async Task LookAsync()
    {
        if (_busy)
        {
            return;
        }

        string folder = _folder.Text.Trim();
        if (folder.Length == 0 || !Directory.Exists(folder))
        {
            _all = [];
            _root = "";
            _loaded = folder.Length > 0;
            ShowRuns();
            _status.Text = folder.Length == 0 ? "Choose a folder, usually the library." : "This folder does not exist.";
            return;
        }

        _busy = true;
        _look.Enabled = false;
        _status.Text = "Reading the logs...";
        var clock = Stopwatch.StartNew();
        try
        {
            _root = folder;
            FolderIndex? known = LibraryIndex.Known(folder);
            if (known is not null)
            {
                // The logs found last time, read at once; then a walk for logs written in new folders since.
                _all = await Task.Run(() => ActivityLog.FindIn(known.Logs));
                ShowRuns();
                _status.Text = "Looking for new logs...";
            }

            FolderIndex fresh = await Task.Run(() => LibraryIndex.Refresh(folder));
            if (known is null || !fresh.Logs.SequenceEqual(known.Logs, StringComparer.OrdinalIgnoreCase))
            {
                _all = await Task.Run(() => ActivityLog.FindIn(fresh.Logs));
            }

            _loaded = true;
            _settings.ActivityFolder = string.Equals(folder, _settings.LibraryPath, StringComparison.OrdinalIgnoreCase) ? "" : folder;
            _save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _all = [];
            _status.Text = ex.Message;
        }
        finally
        {
            _busy = false;
            _look.Enabled = true;
        }

        ShowRuns();
        if (_root.Length > 0)
        {
            int logs = _all.Select(r => r.LogPath).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            _status.Text = $"{Wording.Plural(_all.Count, "run")} in {Wording.Plural(logs, "log")}, read in {ProgressEstimate.Duration(clock.Elapsed)}.";
        }
    }

    private void ShowRuns()
    {
        _filters.Controls.Clear();
        _filterLinks.Clear();
        _filters.Controls.Add(new Label { Text = "Show:", AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(0, 2, 6, 2) });
        AddFilter(null, $"All ({_all.Count})");
        foreach (ActivityKind kind in Enum.GetValues<ActivityKind>())
        {
            AddFilter(kind, $"{ActivityLog.KindText(kind)} ({_all.Count(r => r.Kind == kind)})");
        }

        Theme.Recolor(_filters, Theme.Current);
        foreach ((string key, LinkLabel link) in _filterLinks)
        {
            link.LinkVisited = key == (_kind?.ToString() ?? "");
        }

        IEnumerable<ActivityRun> runs = _all.Where(r => _kind is null || r.Kind == _kind);
        string text = _find.Text.Trim();
        _matches = text.Length == 0 ? [] : ActivityLog.Search(runs, text).ToDictionary(m => m.Run, m => m.Matches);
        _shown = [.. text.Length == 0 ? runs : runs.Where(_matches.ContainsKey)];

        var table = new DataTable();
        table.Columns.Add("When");
        table.Columns.Add("What");
        table.Columns.Add("Folder");
        table.Columns.Add("Summary");
        foreach (ActivityRun run in _shown)
        {
            string summary = _matches.TryGetValue(run, out List<ActivityEntry>? found)
                ? $"{Wording.Plural(found.Count, "match")} in: {run.Summary}"
                : run.Summary;
            table.Rows.Add(run.Start.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), run.KindText, Relative(run.Folder), summary);
        }

        _runs.DataSource = table;
        Theme.StyleGrid(_runs);
        if (text.Length > 0 && _root.Length > 0)
        {
            _status.Text = _shown.Count == 0
                ? $"No file named like \"{text}\" in the logs."
                : $"\"{text}\" is in {Wording.Plural(_shown.Count, "run")}.";
        }

        ShowRun();
    }

    private void AddFilter(ActivityKind? kind, string text)
    {
        var link = new LinkLabel { Text = text, AutoSize = true, Margin = new Padding(0, 2, 16, 2), LinkBehavior = LinkBehavior.HoverUnderline };
        link.LinkClicked += (_, _) =>
        {
            _kind = kind;
            ShowRuns();
        };
        _filterLinks[kind?.ToString() ?? ""] = link;
        _filters.Controls.Add(link);
    }

    /// <summary>A full path relative to the folder looked at; anything else (a day folder, "Recycle Bin") as it is.</summary>
    private string Relative(string path)
    {
        if (_root.Length == 0 || !Path.IsPathFullyQualified(path))
        {
            return path;
        }

        string relative = Path.GetRelativePath(_root, path);
        return relative == "." ? "(this folder)" : relative;
    }

    private ActivityRun? SelectedRun() =>
        _runs.CurrentRow is { Index: >= 0 } row && row.Index < _shown.Count ? _shown[row.Index] : null;

    private ActivityEntry? RowAt(int index) => index >= 0 && index < _rows.Count ? _rows[index] : null;

    /// <summary>The files of the chosen run (only the matches while searching).</summary>
    private void ShowRun()
    {
        ActivityRun? run = SelectedRun();
        _openLog.Enabled = _showLog.Enabled = run is not null;
        if (run is null)
        {
            _runTitle.Text = _all.Count == 0 && _loaded ? "No activity found here" : "";
            _runSummary.Text = _all.Count == 0 && _loaded ? "The logs are written in the folders Sort, Near duplicates, Compress and Review folders work on." : "";
            _rows = [];
            _files.DataSource = null;
            return;
        }

        _runTitle.Text = $"{run.KindText} · {Relative(run.Folder)} · {run.Start.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}";
        _rows = _matches.TryGetValue(run, out List<ActivityEntry>? found) ? found : [.. run.Entries];
        _runSummary.Text = found is null ? run.Summary : $"{found.Count} of {Wording.Plural(run.Entries.Count, "file")} match. {run.Summary}";

        var table = new DataTable();
        table.Columns.Add("File");
        table.Columns.Add("To");
        table.Columns.Add("Why");
        foreach (ActivityEntry entry in _rows)
        {
            table.Rows.Add(entry.Name, Relative(ActivityLog.WentTo(entry)), ActivityLog.Why(entry));
        }

        _files.DataSource = table;
        Theme.StyleGrid(_files);
    }

    private void OpenLog()
    {
        if (SelectedRun() is not { } run)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(run.LogPath) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(FindForm(), ex.Message, Product, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void UpdateAcceptButton()
    {
        if (FindForm() is { } form && Visible)
        {
            form.AcceptButton = RunButton;
        }
    }
}
