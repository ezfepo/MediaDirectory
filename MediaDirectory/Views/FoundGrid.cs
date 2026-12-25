namespace MediaDirectory;

/// <summary>
/// The files of one kind found by the search (exact copies, memes, doubtful files): a box, the picture, why, and where it is;
/// exact copies also show the file that is kept. Space ticks or unticks the selected rows. The ticks of each kind are
/// remembered while another one is shown.
/// </summary>
internal sealed class FoundGrid : DataGridView
{
    private const int ThumbLogical = 110;
    private const string MoveColumn = "Move";
    private const string PictureColumn = "Picture";
    private const string KeptColumn = "Kept";
    private readonly HashSet<string> _ticked = new(StringComparer.OrdinalIgnoreCase);
    private ThumbnailLoader? _thumbnails;
    private bool _filling;
    private bool _bulk;

    public FoundGrid()
    {
        Dock = DockStyle.Fill;
        AllowUserToAddRows = false;
        AllowUserToDeleteRows = false;
        AllowUserToResizeRows = false;
        RowHeadersVisible = false;
        SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        AutoGenerateColumns = false;
        BackgroundColor = Theme.Card;
        BorderStyle = BorderStyle.None;
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        GridColor = Theme.Separator;
        EnableHeadersVisualStyles = false;
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        ShowCellToolTips = false;
        Margin = Padding.Empty;
        Columns.Add(new DataGridViewCheckBoxColumn { Name = MoveColumn, HeaderText = "Move" });
        Columns.Add(new DataGridViewImageColumn { Name = KeptColumn, HeaderText = "Kept", ImageLayout = DataGridViewImageCellLayout.Zoom, ReadOnly = true });
        Columns.Add(new DataGridViewImageColumn { Name = PictureColumn, HeaderText = "Picture", ImageLayout = DataGridViewImageCellLayout.Zoom, ReadOnly = true });
        Columns.Add(TextColumn("Why", 35));
        Columns.Add(TextColumn("File", 65));
        ColumnHeadersDefaultCellStyle.Font = Theme.Strong;
        Theme.StyleGrid(this);
        FileMenu.Attach(this, PathAt);
    }

    /// <summary>Raised when a box changes.</summary>
    public event EventHandler? TicksChanged;

    /// <summary>The ticked files of the kind shown.</summary>
    public List<FoundFile> Ticked => [.. Files.Where(f => _ticked.Contains(Key(f)))];

    /// <summary>The files of the selected rows.</summary>
    public List<FoundFile> Selected => [.. SelectedRows.Cast<DataGridViewRow>().Select(r => r.Tag).OfType<FoundFile>()];

    public IEnumerable<FoundFile> Files => Rows.Cast<DataGridViewRow>().Select(r => r.Tag).OfType<FoundFile>();

    /// <summary>Forgets the ticks, for the results of a new search.</summary>
    /// <param name="thumbnails">Shared with the page's other list.</param>
    public void Start(IEnumerable<FoundFile> found, ThumbnailLoader? thumbnails)
    {
        _thumbnails = thumbnails;
        _ticked.Clear();
        _ticked.UnionWith(found.Where(f => LibrarySearch.StartsTicked(f.Kind)).Select(Key));
        Rows.Clear();
    }

    /// <summary>Shows the files of one kind.</summary>
    public void ShowKind(FindKind kind, IEnumerable<FoundFile> files, string root)
    {
        int thumb = LogicalToDeviceUnits(ThumbLogical);
        AccessibleName = LibrarySearch.Title(kind);
        Columns[MoveColumn]!.Width = LogicalToDeviceUnits(64);
        Columns[KeptColumn]!.Visible = kind == FindKind.ExactCopies;
        Columns[PictureColumn]!.HeaderText = kind == FindKind.ExactCopies ? "Exact copy" : "Picture";
        Columns[KeptColumn]!.Width = Columns[PictureColumn]!.Width = thumb + LogicalToDeviceUnits(12);
        Columns["Why"]!.FillWeight = kind == FindKind.ExactCopies ? 50 : 35; // names a file, as wide as the other one
        Columns["File"]!.FillWeight = 100 - Columns["Why"]!.FillWeight;
        RowTemplate.Height = thumb + LogicalToDeviceUnits(8);
        _filling = true;
        Rows.Clear();
        foreach (FoundFile file in files)
        {
            DataGridViewRow row = Rows[Rows.Add()];
            row.Tag = file;
            row.Cells[MoveColumn].Value = _ticked.Contains(Key(file));
            row.Cells["Why"].Value = file.Kept is { } kept ? $"same as{Environment.NewLine}{NameAndFolder(root, kept.Path)}" : file.Reason;
            row.Cells["File"].Value = $"{NameAndFolder(root, file.Path)}{Environment.NewLine}{Wording.FileSize(file.Size)}";
        }

        _filling = false;
        ClearSelection();
        CurrentCell = null;
        TicksChanged?.Invoke(this, EventArgs.Empty);
    }

    public void TickAll(bool value) => Tick(Rows.Cast<DataGridViewRow>(), value);

    /// <summary>Ticks or unticks many rows and tells of it once: after every box, a long list froze the window.</summary>
    private void Tick(IEnumerable<DataGridViewRow> rows, bool value)
    {
        _bulk = true;
        try
        {
            foreach (DataGridViewRow row in rows)
            {
                row.Cells[MoveColumn].Value = value;
            }
        }
        finally
        {
            _bulk = false;
        }

        TicksChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyData == Keys.Space)
        {
            List<DataGridViewRow> rows = [.. SelectedRows.Cast<DataGridViewRow>()];
            EndEdit(); // a box being edited would keep showing its old value
            Tick(rows, !rows.All(r => r.Cells[MoveColumn].Value is true));

            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.KeyData == Keys.Space)
        {
            e.Handled = true; // the box itself ticks when Space is released, which would undo the change
            return;
        }

        base.OnKeyUp(e);
    }

    protected override void OnCurrentCellDirtyStateChanged(EventArgs e)
    {
        base.OnCurrentCellDirtyStateChanged(e);
        if (IsCurrentCellDirty)
        {
            CommitEdit(DataGridViewDataErrorContexts.Commit);
        }
    }

    protected override void OnCellValueChanged(DataGridViewCellEventArgs e)
    {
        base.OnCellValueChanged(e);
        if (_filling || e.RowIndex < 0 || Columns[e.ColumnIndex].Name != MoveColumn || Rows[e.RowIndex].Tag is not FoundFile file)
        {
            return;
        }

        if (Rows[e.RowIndex].Cells[MoveColumn].Value is true)
        {
            _ticked.Add(Key(file));
        }
        else
        {
            _ticked.Remove(Key(file));
        }

        if (!_bulk)
        {
            TicksChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnCellFormatting(DataGridViewCellFormattingEventArgs e)
    {
        base.OnCellFormatting(e);
        if (PathAt(e.RowIndex, e.ColumnIndex) is { } path && _thumbnails is not null)
        {
            // Asked for only when the row is shown, so a long list opens at once.
            e.Value = _thumbnails.Get(path, MediaOrganizer.IsVideo(path));
            e.FormattingApplied = true;
        }
    }

    /// <summary>The file a picture cell shows; null for any other cell.</summary>
    private string? PathAt(int row, int column) =>
        row < 0 || column < 0 || Rows[row].Tag is not FoundFile file ? null
        : Columns[column].Name switch
        {
            PictureColumn => file.Path,
            KeptColumn => file.Kept?.Path,
            _ => null,
        };

    /// <summary>The name on a line of its own: a path has no spaces to wrap at, and its end is what matters.</summary>
    private static string NameAndFolder(string root, string path) =>
        $"{Path.GetFileName(path)}{Environment.NewLine}in {Path.GetRelativePath(root, Path.GetDirectoryName(path)!)}";

    private static string Key(FoundFile file) => $"{file.Kind}|{file.Path}";

    private static DataGridViewTextBoxColumn TextColumn(string name, float weight) => new()
    {
        Name = name,
        HeaderText = name,
        AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
        FillWeight = weight,
        ReadOnly = true,
        SortMode = DataGridViewColumnSortMode.NotSortable,
        DefaultCellStyle = new DataGridViewCellStyle
        {
            WrapMode = DataGridViewTriState.True,
            Alignment = DataGridViewContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 0, 0),
        },
    };
}
