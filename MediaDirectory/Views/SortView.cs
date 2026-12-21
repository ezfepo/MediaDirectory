namespace MediaDirectory;

/// <summary>The "Sort new files" section: a folder, the cleanup steps and the button that runs the pipeline.</summary>
internal sealed class SortView : UserControl
{
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly ComboBox _folder = new()
    {
        Dock = DockStyle.Fill,
        Font = Theme.Body,
        AutoCompleteMode = AutoCompleteMode.SuggestAppend,
        AutoCompleteSource = AutoCompleteSource.FileSystemDirectories,
        Margin = new Padding(0, 2, 8, 0),
    };
    private readonly Button _browse = Theme.SecondaryButton("Browse...");
    private readonly CheckBox _duplicates = OptionCheck("Exact duplicates");
    private readonly CheckBox _review = OptionCheck("Doubtful files");
    private readonly CheckBox _classifier = OptionCheck("Memes and flyers");
    private readonly CheckBox _byMonth = OptionCheck("Group by month");
    private readonly Label _status = new()
    {
        Dock = DockStyle.Fill,
        AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = Theme.Muted,
        Font = Theme.Small,
    };
    private readonly Button _run = Theme.PrimaryButton("Sort files");
    private readonly FolderBrowserDialog _dialog = new();

    public SortView(AppSettings settings, Action save)
    {
        _settings = settings;
        _save = save;
        Dock = DockStyle.Fill;
        BackColor = Theme.Content;
        Font = Theme.Body;

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(36, 28, 36, 20) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(Theme.TitleLabel("Sort new files"));
        Label intro = Theme.MutedLabel("Moves every photo and video of a folder into a day folder, after taking out duplicates and doubtful files.");
        intro.Margin = new Padding(0, 0, 0, 18);
        root.Controls.Add(intro);

        var folderCard = new Card();
        folderCard.AddRow(new Label { Text = "Folder to sort", Font = Theme.Strong, AutoSize = true, Margin = new Padding(0, 0, 0, 6) });
        var folderRow = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = Padding.Empty };
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        folderRow.Controls.Add(_folder, 0, 0);
        folderRow.Controls.Add(_browse, 1, 0);
        folderCard.AddRow(folderRow);
        folderCard.AddRow(Theme.MutedLabel("Only the files directly inside the folder are sorted; its subfolders are left alone.", Theme.Small));
        root.Controls.Add(folderCard);

        var options = new Card { Padding = new Padding(18, 8, 18, 8) };
        options.AddRow(OptionRow(_duplicates, "Against the library and each other", MediaOrganizer.DuplicatesFolder));
        options.AddRow(Theme.Line(Theme.Separator));
        options.AddRow(OptionRow(_review, "Screenshots, stickers, no EXIF and low resolution", MediaOrganizer.ReviewFolder));
        options.AddRow(Theme.Line(Theme.Separator));
        options.AddRow(OptionRow(_classifier, "Faces and text, checked on this computer", MediaOrganizer.ClassifiedFolder));
        options.AddRow(Theme.Line(Theme.Separator));
        options.AddRow(OptionRow(_byMonth, @"yyyy-MM\yyyy-MM-dd instead of yyyy-MM-dd", null));
        root.Controls.Add(options);

        root.Controls.Add(new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty });
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        root.Controls.Add(Theme.Line(Theme.Border));
        var footer = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 0) };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.Controls.Add(_status, 0, 0);
        footer.Controls.Add(_run, 1, 0);
        root.Controls.Add(footer);
        Controls.Add(root);

        _duplicates.Checked = settings.DetectDuplicates;
        _review.Checked = settings.FlagSuspicious;
        _classifier.Checked = settings.UseClassifier;
        _byMonth.Checked = settings.GroupByMonth;
        RefreshRecentFolders();
        _folder.Text = settings.RecentFolders.FirstOrDefault() ?? "";
        ShowLastRun();

        _duplicates.CheckedChanged += (_, _) => Store(() => _settings.DetectDuplicates = _duplicates.Checked);
        _review.CheckedChanged += (_, _) => Store(() => _settings.FlagSuspicious = _review.Checked);
        _classifier.CheckedChanged += (_, _) => Store(() => _settings.UseClassifier = _classifier.Checked);
        _byMonth.CheckedChanged += (_, _) => Store(() => _settings.GroupByMonth = _byMonth.Checked);
        _browse.Click += (_, _) => Browse();
        _run.Click += async (_, _) => await RunAsync();
    }

    public bool IsBusy { get; private set; }

    public Button RunButton => _run;

    /// <summary>Reloads the recent folders, which can be cleared from Settings.</summary>
    public void RefreshRecentFolders()
    {
        string text = _folder.Text;
        _folder.Items.Clear();
        _folder.Items.AddRange([.. _settings.RecentFolders]);
        _folder.Text = text;
    }

    private static CheckBox OptionCheck(string text) =>
        new() { Text = text, Font = Theme.Strong, AutoSize = true, Margin = new Padding(0, 4, 0, 0) };

    /// <summary>A check box with its explanation under it and, on the right, the folder its files go to.</summary>
    private static TableLayoutPanel OptionRow(CheckBox check, string description, string? folder)
    {
        var row = new TableLayoutPanel { ColumnCount = 2, RowCount = 2, AutoSize = true, Margin = new Padding(0, 4, 0, 4) };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.Controls.Add(check, 0, 0);
        Label text = Theme.MutedLabel(description, Theme.Small);
        text.Margin = new Padding(20, 0, 0, 4);
        row.Controls.Add(text, 0, 1);
        if (folder is not null)
        {
            Label chip = Theme.Chip(folder);
            row.Controls.Add(chip, 1, 0);
            row.SetRowSpan(chip, 2);
        }

        return row;
    }

    private void Store(Action change)
    {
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

    private void ShowLastRun() =>
        _status.Text = _settings.LastSortTime is DateTime when && _settings.LastSortSummary is { } summary
            ? $"Last run: {when:g}, {summary}"
            : "";

    private async Task RunAsync()
    {
        string directory = _folder.Text.Trim();
        IWin32Window? owner = FindForm();
        if (directory.Length == 0 || !Directory.Exists(directory))
        {
            MessageBox.Show(owner, "Please select a valid folder first.", "Media Directory", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string library = _settings.LibraryPath;
        if (_duplicates.Checked && library.Length > 0 && !Directory.Exists(library))
        {
            MessageBox.Show(owner, $"The library folder {library} does not exist. Change it in Settings.", "Media Directory",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _settings.AddRecentFolder(directory);
        _save();
        RefreshRecentFolders();

        var options = new OrganizeOptions(directory, library, _duplicates.Checked, _review.Checked, _classifier.Checked, _byMonth.Checked);
        var progress = new Progress<string>(message => _status.Text = message);
        SetBusy(true);
        try
        {
            OrganizeSummary summary = await Task.Run(() => MediaOrganizer.RunAsync(options, progress));
            _settings.LastSortTime = DateTime.Now;
            _settings.LastSortSummary = ShortSummary(summary);
            _save();
            ShowLastRun();
            MessageBox.Show(owner, SummaryText(summary), "Media Directory", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            _status.Text = "Stopped by an error.";
            MessageBox.Show(owner, ex.Message, "Media Directory", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        IsBusy = busy;
        UseWaitCursor = busy;
        _run.Enabled = _browse.Enabled = _folder.Enabled = !busy;
        _duplicates.Enabled = _review.Enabled = _classifier.Enabled = _byMonth.Enabled = !busy;
    }

    internal static string ShortSummary(OrganizeSummary s)
    {
        List<string> parts = [$"{s.Dated} sorted"];
        if (s.Duplicates > 0)
        {
            parts.Add($"{s.Duplicates} duplicates");
        }

        if (s.Review + s.Classified > 0)
        {
            parts.Add($"{s.Review + s.Classified} set aside to review");
        }

        if (s.Failed > 0)
        {
            parts.Add($"{s.Failed} errors");
        }

        return string.Join(", ", parts);
    }

    internal static string SummaryText(OrganizeSummary s)
    {
        List<string> lines =
        [
            $"Moved to day folders: {s.Dated}",
            $"Exact duplicates → {MediaOrganizer.DuplicatesFolder}: {s.Duplicates}",
            $"Memes, flyers and screenshots → {MediaOrganizer.ClassifiedFolder}: {s.Classified}",
            $"Doubtful → {MediaOrganizer.ReviewFolder}: {s.Review}",
        ];

        if (s.LeftInPlace > 0)
        {
            lines.Add($"Left in place (a file with that name already existed): {s.LeftInPlace}");
        }

        if (s.Failed > 0)
        {
            lines.Add($"Errors: {s.Failed}");
        }

        if (s.LibraryFiles > 0)
        {
            lines.Add($"Library files compared: {s.LibraryFiles}");
        }

        if (s.ClassifierUnavailable)
        {
            lines.Add("");
            lines.Add("The content classifier is not available on this Windows install (face detection or OCR), so it was skipped.");
        }

        lines.Add("");
        lines.Add($"Per-file details in {MediaOrganizer.LogFileName}.");
        return string.Join(Environment.NewLine, lines);
    }
}
