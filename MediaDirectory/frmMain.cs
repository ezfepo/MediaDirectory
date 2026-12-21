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
    private readonly frmSimilar _near;
    private readonly frmCompress _compress;
    private readonly SettingsView _settingsView;
    private string _current = "";

    public frmMain()
        : this(AppSettings.Load(AppSettings.DefaultPath, AppSettings.LegacyLibraryPath,
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)))
    {
    }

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
        ClientSize = new Size(1200, 760);
        MinimumSize = new Size(940, 640);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;

        _sort = new SortView(settings, Save);
        string library = Directory.Exists(settings.LibraryPath) ? settings.LibraryPath : settings.RecentFolders.FirstOrDefault() ?? "";
        _near = Embed(new frmSimilar(library, settings, Save));
        _compress = Embed(new frmCompress(settings.RecentFolders.FirstOrDefault() ?? "", settings.LibraryPath, settings, Save));
        _settingsView = new SettingsView(settings, Save);
        _settingsView.Changed += (_, _) => SettingsChanged();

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
        nav.Controls.Add(AddSection(NearKey, "Near duplicates", Theme.GlyphCopies,
            Frame("Near duplicates", "Smaller or lower-quality copies of the same photo or video, such as WhatsApp versions.", _near)));
        nav.Controls.Add(AddSection(CompressKey, "Compress videos", Theme.GlyphVideo,
            Frame("Compress videos", "Re-encodes large videos to H.265. Originals are kept in _originals.", _compress)));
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

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        string? busy = _sort.IsBusy ? SortKey : _near.IsBusy ? NearKey : _compress.IsBusy ? CompressKey : null;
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

    /// <summary>Ctrl+1 to Ctrl+4 open the sections in menu order.</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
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
                ActiveControl = section.Button; // not the first text box of the section, which would select its text
            }
        }

        AcceptButton = key == SortKey ? _sort.RunButton : null;
        _settings.LastSection = key;
        Save();
    }

    private void SettingsChanged()
    {
        ShowLibrary();
        _sort.RefreshRecentFolders();
    }

    private void ShowLibrary()
    {
        _libraryPath.Text = _settings.LibraryPath.Length > 0 ? _settings.LibraryPath : "Not set";
        _tips.SetToolTip(_libraryPath, _settings.LibraryPath);
    }

    /// <summary>Turns a window into a page of this one.</summary>
    private static T Embed<T>(T form) where T : Form
    {
        form.TopLevel = false;
        form.FormBorderStyle = FormBorderStyle.None;
        form.MinimumSize = Size.Empty;
        form.Dock = DockStyle.Fill;
        form.BackColor = Theme.Content;
        form.Visible = true;
        ShrinkButtons(form);
        return form;
    }

    /// <summary>
    /// Buttons only grow by default, so they would keep the size the window scaling gave them on top of their text;
    /// sized to their text they look the same at every display scale.
    /// </summary>
    private static void ShrinkButtons(Control parent)
    {
        foreach (Control control in parent.Controls)
        {
            if (control is Button { AutoSize: true } button)
            {
                button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                button.MinimumSize = new Size(0, 32);
                button.Padding = new Padding(8, 0, 8, 0);
            }

            ShrinkButtons(control);
        }
    }

    /// <summary>A section title and its explanation above the content.</summary>
    private static TableLayoutPanel Frame(string title, string explanation, Control body)
    {
        var frame = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(36, 28, 36, 12), BackColor = Theme.Content };
        frame.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        frame.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        frame.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        frame.Controls.Add(Theme.TitleLabel(title));
        Label intro = Theme.MutedLabel(explanation);
        intro.Margin = new Padding(0, 0, 0, 12);
        frame.Controls.Add(intro);
        body.Dock = DockStyle.Fill;
        body.Margin = Padding.Empty;
        frame.Controls.Add(body);
        return frame;
    }
}
