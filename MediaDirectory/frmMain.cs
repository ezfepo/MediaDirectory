using Microsoft.Win32;

namespace MediaDirectory;

/// <summary>
/// The main window: a side menu with the sections and, on the right, the section that is open. Sections keep running
/// while another one is shown; the window does not close while one of them is busy.
/// </summary>
internal sealed class frmMain : Form
{
    private const string SortKey = "sort";
    private const string NearKey = "near-duplicates";
    private const string CompressKey = "compress";
    private const string ReviewKey = "review";
    private const string ActivityKey = "activity";
    private const string SettingsKey = "settings";

    private readonly AppSettings _settings;
    private readonly Panel _content = new() { Dock = DockStyle.Fill, BackColor = Theme.Content };
    private readonly Label _libraryPath = new()
    {
        Dock = DockStyle.Fill,
        AutoSize = false,
        Height = 24,
        AutoEllipsis = true,
        Font = Theme.Strong,
        ForeColor = Theme.Text,
        Margin = new Padding(12, 0, 0, 0),
    };
    private readonly ToolTip _tips = new();
    private readonly List<(string Key, NavButton Button, Control Page)> _sections = [];
    private readonly SortView _sort;
    private readonly NearDuplicatesView _near;
    private readonly CompressView _compress;
    private readonly ReviewView _review;
    private readonly ActivityView _activity;
    private readonly SettingsView _settingsView;
    private readonly Taskbar _taskbar;
    private NavButton? _runningButton;
    private readonly OperationGate _gate;
    private string _current = "";

    /// <summary>Opens on settings that were read (<see cref="AppSettings.LoadOrGiveUp"/>), never on unsaved defaults.</summary>
    public frmMain(AppSettings settings)
    {
        _settings = settings;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = Theme.Body;
        Text = "Media Directory";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        BackColor = Theme.NavBackground;
        ForeColor = Theme.Text; // what every control without a colour of its own takes
        ClientSize = new Size(1200, 760);
        MinimumSize = new Size(940, 640);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;

        var gate = new OperationGate(OperationGate.DefaultLockPath, OperationGate.DefaultLockProblem); // one operation at a time, here and in any other window
        _gate = gate;
        // Shown before the operation does anything (and before its own questions), while it holds its turn.
        gate.LockUnavailable += (_, problem) => MessageBox.Show(this, problem, "Media Directory", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        // The taskbar button shows how far an operation is, and the side menu where one ended out of sight.
        _taskbar = new Taskbar(this);
        gate.Started += (_, page) =>
        {
            _taskbar.Started();
            _runningButton = _sections.FirstOrDefault(s => s.Button.Text == page).Button;
            _runningButton?.Running = "…"; // the side menu shows where something runs, from any section
        };
        gate.ProgressChanged += (_, fraction) =>
        {
            _taskbar.Progress(fraction);
            _runningButton?.Running = Wording.Percent(fraction);
        };
        gate.Ended += (_, ended) =>
        {
            _taskbar.Ended(ended.Failed);
            _runningButton?.Running = null;
            _runningButton = null;
            if (_sections.FirstOrDefault(s => s.Button.Text == ended.Page) is { Button: { } button } section && section.Key != _current)
            {
                button.Dot = true;
            }

            if (ended.Page is "Sort new files" or "Near duplicates" or "Review folders")
            {
                _ = CountWaitingAsync(walk: true); // those change what waits for review
            }
        };
        _sort = new SortView(settings, Save, gate);
        _near = new NearDuplicatesView(settings, Save, gate);
        _compress = new CompressView(settings, Save, gate);
        _review = new ReviewView(settings, Save, gate);
        _review.GoTo += (_, key) => ShowSection(key);
        _sort.LibraryChosen += (_, _) => SettingsChanged();
        _activity = new ActivityView(settings, Save);
        _settingsView = new SettingsView(settings, Save);
        _settingsView.Changed += (_, _) => SettingsChanged();
        _settingsView.AppearanceChanged += (_, _) => Theme.Switch(this, _settings.Appearance);
        // "Same as Windows" follows a change of Windows' app mode while the window is open.
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        Disposed += (_, _) => SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;

        var nav = new TableLayoutPanel
        {
            Dock = DockStyle.Left,
            Width = 248,
            ColumnCount = 1,
            Padding = new Padding(12, 12, 12, 14),
            BackColor = Theme.NavBackground,
        };
        nav.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        nav.Controls.Add(AddSection(SortKey, "Sort new files", Theme.GlyphSort, _sort));
        nav.Controls.Add(AddSection(NearKey, "Near duplicates", Theme.GlyphCopies, _near));
        nav.Controls.Add(AddSection(CompressKey, "Compress videos", Theme.GlyphVideo, _compress));
        nav.Controls.Add(AddSection(ReviewKey, "Review folders", Theme.GlyphReview, _review));
        nav.Controls.Add(AddSection(ActivityKey, "Activity log", Theme.GlyphActivity, _activity));
        var filler = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        nav.Controls.Add(filler);
        nav.Controls.Add(Theme.Line(Theme.Border));
        nav.Controls.Add(new Label { Text = "Library", Font = Theme.Small, ForeColor = Theme.Muted, AutoSize = true, Margin = new Padding(12, 6, 0, 2) });
        nav.Controls.Add(_libraryPath);
        var change = new LinkLabel { Text = "Change library", AutoSize = true, Margin = new Padding(12, 2, 0, 8) };
        change.LinkClicked += (_, _) => ShowSection(SettingsKey);
        nav.Controls.Add(change);
        nav.Controls.Add(AddSection(SettingsKey, "Settings", Theme.GlyphSettings, _settingsView));
        for (int i = 0; i < nav.Controls.Count; i++)
        {
            nav.RowStyles.Add(nav.Controls[i] == filler ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
        }

        // Docking takes the controls from the last added: the menu first, then its border, then the section.
        Controls.Add(_content);
        Controls.Add(new Panel { Dock = DockStyle.Left, Width = 1, BackColor = Theme.Border });
        Controls.Add(nav);
        ResumeLayout(false);
        Theme.Recolor(this, Theme.Current); // links, lists and text boxes in the colours of the look
        ShowShortcuts(this);

        ShowLibrary();
        ShowSection(_sections.Any(s => s.Key == settings.LastSection) ? settings.LastSection! : SortKey);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (_settings.WindowWidth > 0 && _settings.WindowHeight > 0)
        {
            Rectangle area = Screen.FromControl(this).WorkingArea;
            Size = new Size(Math.Min(_settings.WindowWidth, area.Width), Math.Min(_settings.WindowHeight, area.Height));
            CenterToScreen();
        }

        if (_settings.WindowMaximized)
        {
            WindowState = FormWindowState.Maximized;
        }
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        await CountWaitingAsync(walk: true);
    }

    /// <summary>
    /// Shows on Review folders how many files in the library wait for review: at once from the folders found last time,
    /// then, with <paramref name="walk"/>, after looking for folders added since. Only reads.
    /// </summary>
    private async Task CountWaitingAsync(bool walk)
    {
        NavButton review = _sections.First(s => s.Key == ReviewKey).Button;
        string library = _settings.LibraryPath;
        if (library.Length == 0 || !Directory.Exists(library))
        {
            review.Badge = null;
            return;
        }

        try
        {
            if (LibraryIndex.Known(library) is { } known)
            {
                review.Badge = Waiting(await Task.Run(() => ReviewFolders.CountWaiting(known.SideFolders)));
            }

            if (walk)
            {
                FolderIndex fresh = await Task.Run(() => LibraryIndex.Refresh(library));
                review.Badge = Waiting(await Task.Run(() => ReviewFolders.CountWaiting(fresh.SideFolders)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // only a hint: left as it was
        }

        static string? Waiting(int count) => count switch
        {
            0 => null,
            > 999 => "999+",
            _ => count.ToString(System.Globalization.CultureInfo.CurrentCulture),
        };
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        _taskbar.Seen(_gate.Running is not null);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.UseDarkTitleBar(this);
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        // App mode (General) and contrast themes (Accessibility, Color); Switch does nothing when the look stays the same.
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Accessibility or UserPreferenceCategory.Color && IsHandleCreated)
        {
            BeginInvoke(() =>
            {
                Theme.Switch(this, _settings.Appearance); // raised on another thread
                _settingsView.LoadValues(); // its note on contrast themes
            });
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        string? busy = _sort.IsBusy ? SortKey : _near.IsBusy ? NearKey : _compress.IsBusy ? CompressKey : _review.IsBusy ? ReviewKey : null;
        if (busy is not null && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            ShowSection(busy);
            MessageBox.Show(this, "This section is still working. Cancel it, or wait until it ends, before closing.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        Rectangle bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        _settings.WindowWidth = bounds.Width;
        _settings.WindowHeight = bounds.Height;
        _settings.WindowMaximized = WindowState == FormWindowState.Maximized;
        Save();
        base.OnFormClosing(e);
    }

    /// <summary>
    /// Ctrl+1 to Ctrl+6 open the sections in menu order; Ctrl+F, F5 and Esc go to the open section (search, read again,
    /// cancel). Esc only stops something running; otherwise it does what it always does.
    /// </summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_sections.FirstOrDefault(s => s.Key == _current).Page is IShortcutPage page)
        {
            switch (keyData)
            {
                case Keys.Control | Keys.F:
                    page.FocusFind();
                    return true;
                case Keys.F5 when page.ReadAgain():
                    return true;
                case Keys.Escape when page.CancelRunning():
                    return true;
            }
        }

        Keys key = keyData & Keys.KeyCode;
        if ((keyData & Keys.Modifiers) == Keys.Control && key is >= Keys.D1 and <= Keys.D9)
        {
            int index = key - Keys.D1;
            if (index < _sections.Count)
            {
                ShowSection(_sections[index].Key);
                return true;
            }
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void Save() => _settings.Save(AppSettings.DefaultPath);


    /// <summary>The shortcut of each button that has one, in its tooltip, so they can be found.</summary>
    private void ShowShortcuts(Control root)
    {
        foreach (Control control in root.Controls)
        {
            string? tip = control switch
            {
                Button { Text: "Look again" } => "Look again (F5)",
                Button { Text: "Cancel" } => "Cancel (Esc)",
                TextBox { PlaceholderText: "file name" } => "Find a file in every log (Ctrl+F)",
                _ => null,
            };
            if (tip is not null)
            {
                _tips.SetToolTip(control, tip);
            }

            ShowShortcuts(control);
        }
    }

    private NavButton AddSection(string key, string text, string glyph, Control page)
    {
        var button = new NavButton(text, glyph);
        button.Click += (_, _) => ShowSection(key);
        _tips.SetToolTip(button, $"{text} (Ctrl+{_sections.Count + 1})");
        page.Visible = false;
        _content.Controls.Add(page);
        _sections.Add((key, button, page));
        return button;
    }

    private void ShowSection(string key)
    {
        if (key == _current)
        {
            return;
        }

        _current = key;
        foreach ((string Key, NavButton Button, Control Page) section in _sections)
        {
            bool shown = section.Key == key;
            section.Button.Selected = shown;
            section.Page.Visible = shown;
            if (shown)
            {
                section.Button.Dot = false; // seen
                ActiveControl = section.Button; // not the first text box of the section, which would select its text
            }
        }

        AcceptButton = key switch
        {
            SortKey => _sort.RunButton,
            NearKey => _near.RunButton,
            CompressKey => _compress.RunButton,
            ReviewKey => _review.RunButton,
            ActivityKey => _activity.RunButton,
            _ => null,
        };
        _settings.LastSection = key;
        Save();
    }

    private void SettingsChanged()
    {
        ShowLibrary();
        _sort.RefreshLibraryCard();
        _ = CountWaitingAsync(walk: true);
        _sort.RefreshRecentFolders();
        _near.ApplySettings();
        _compress.ApplySettings();
        _review.RefreshFolders();
        _activity.RefreshFolders();
    }

    private void ShowLibrary()
    {
        _libraryPath.Text = _settings.LibraryPath.Length > 0 ? _settings.LibraryPath : "Not set";
        _tips.SetToolTip(_libraryPath, _settings.LibraryPath);
    }
}
