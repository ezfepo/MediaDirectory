using System.Data;
using System.Globalization;
using System.Text;

namespace MediaDirectory;

/// <summary>
/// One filter box above each column of a grid bound to a <see cref="DataTable"/>: text columns match
/// "contains", number columns take "&gt; 100" or "&lt; 5", and the given columns offer their values in a list.
/// </summary>
internal sealed class GridFilterRow : Panel
{
    private const string All = "(all)";

    private readonly DataGridView _grid;
    private readonly Dictionary<string, Control> _boxes = [];

    /// <summary>Column name → the data column it filters, when they differ (e.g. a duration filtered as seconds).</summary>
    private readonly Dictionary<string, string> _sources = [];

    private DataTable? _table;
    private string _extra = "";

    public GridFilterRow(DataGridView grid)
    {
        _grid = grid;
        Dock = DockStyle.Top;
        Height = 27; // until the boxes exist: their height follows the screen scaling

        grid.ColumnWidthChanged += (_, _) => Arrange();
        grid.ColumnDisplayIndexChanged += (_, _) => Arrange();
        grid.Scroll += (_, _) => Arrange();
        grid.SizeChanged += (_, _) => Arrange();
        grid.DataBindingComplete += (_, _) => Arrange();
    }

    /// <summary>Raised after the filter of the table's default view changed.</summary>
    public event EventHandler? Filtered;

    /// <summary>A condition added to the boxes' ones, such as the group a tile above the grid shows; empty for none.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Extra
    {
        get => _extra;
        set
        {
            _extra = value;
            Apply();
        }
    }

    public void Build(DataTable table, string[] listColumns, Dictionary<string, string> sources)
    {
        _table = table;
        _boxes.Clear();
        _sources.Clear();
        foreach (var (column, source) in sources)
        {
            _sources[column] = source;
        }

        foreach (Control control in Controls.Cast<Control>().ToArray())
        {
            control.Dispose();
        }

        foreach (DataGridViewColumn column in _grid.Columns)
        {
            if (!column.Visible)
            {
                continue;
            }

            string name = column.Name;
            Type type = table.Columns[Source(name)]!.DataType;
            Control box;
            if (type == typeof(bool) || listColumns.Contains(name))
            {
                var list = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, DropDownWidth = 230 };
                list.Items.Add(All);
                list.SelectedIndex = 0;
                if (type == typeof(bool))
                {
                    list.Items.AddRange(["yes", "no"]);
                }
                else
                {
                    list.DropDown += (_, _) => FillValues(list, name);
                }

                list.SelectedIndexChanged += (_, _) => Apply();
                box = list;
            }
            else
            {
                var text = new TextBox { PlaceholderText = type == typeof(string) ? "filter" : "> 0" };
                text.TextChanged += (_, _) => Apply();
                box = text;
            }

            _boxes[name] = box;
            Controls.Add(box);
        }

        Arrange();
    }

    public void Clear()
    {
        _extra = "";
        foreach (Control box in _boxes.Values)
        {
            if (box is ComboBox list)
            {
                list.SelectedIndex = 0;
            }
            else
            {
                box.Text = "";
            }
        }
    }

    private string Source(string column) => _sources.GetValueOrDefault(column, column);

    private void FillValues(ComboBox list, string column)
    {
        string[] values = _table!.Rows.Cast<DataRow>()
            .Select(r => r[Source(column)].ToString() ?? "")
            .Where(v => v.Length > 0)
            .Distinct()
            .Order()
            .ToArray();
        object? current = list.SelectedItem;
        if (list.Items.Count == values.Length + 1 && list.Items.Cast<string>().Skip(1).SequenceEqual(values))
        {
            return;
        }

        list.Items.Clear();
        list.Items.Add(All);
        list.Items.AddRange(values);
        list.SelectedItem = current is not null && list.Items.Contains(current) ? current : All;
    }

    private void Arrange()
    {
        if (_boxes.Count == 0)
        {
            return;
        }

        int tallest = _boxes.Values.Max(b => b.Height);
        Height = tallest + 6;
        foreach (var (name, box) in _boxes)
        {
            if (_grid.Columns[name] is not { } column)
            {
                continue;
            }

            Rectangle area = _grid.GetColumnDisplayRectangle(column.Index, false);
            box.Visible = area.Width > 0;
            box.SetBounds(_grid.Left - Left + area.Left, 3 + (tallest - box.Height) / 2, area.Width - 1, box.Height);
        }
    }

    private void Apply()
    {
        if (_table is null)
        {
            return;
        }

        List<string> parts = _extra.Length > 0 ? [$"({_extra})"] : [];
        foreach (var (name, box) in _boxes)
        {
            string value = box.Text.Trim();
            string source = Source(name);
            Type type = _table.Columns[source]!.DataType;
            if (value.Length == 0 || value == All)
            {
                continue;
            }

            if (type == typeof(bool))
            {
                parts.Add($"[{source}] = {(value == "yes" ? "true" : "false")}");
            }
            else if (box is ComboBox)
            {
                parts.Add($"[{source}] = '{value.Replace("'", "''")}'");
            }
            else if (type == typeof(string))
            {
                parts.Add($"[{source}] LIKE '%{EscapeLike(value)}%'");
            }
            else if (NumberCondition(value) is { } condition)
            {
                parts.Add($"[{source}] {condition}");
            }
        }

        _grid.EndEdit();
        _table.DefaultView.RowFilter = string.Join(" AND ", parts);
        Filtered?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>"&gt; 100", "&lt;=5,5" or "100" (at least) → an expression; null while it is still incomplete.</summary>
    private static string? NumberCondition(string text)
    {
        string op = new(text.TakeWhile(c => c is '<' or '>' or '=').ToArray());
        string number = text[op.Length..].Trim().Replace(',', '.');
        if (op is not ("" or "<" or "<=" or ">" or ">=" or "=") ||
            !double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
        {
            return null;
        }

        return $"{(op.Length == 0 ? ">=" : op)} {value.ToString(CultureInfo.InvariantCulture)}";
    }

    private static string EscapeLike(string value)
    {
        var escaped = new StringBuilder();
        foreach (char c in value)
        {
            escaped.Append(c switch
            {
                '[' or ']' or '%' or '*' => $"[{c}]",
                '\'' => "''",
                _ => c.ToString(),
            });
        }

        return escaped.ToString();
    }
}
