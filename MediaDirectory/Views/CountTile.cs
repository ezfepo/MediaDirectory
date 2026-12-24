namespace MediaDirectory;

/// <summary>A group of files: how many, a short note and a link that shows only them.</summary>
internal sealed class CountTile
{
    private readonly Label _count = new() { AutoSize = true, Font = new Font("Segoe UI Semibold", 18f), ForeColor = Theme.Text, Margin = new Padding(0, 2, 0, 0) };
    private readonly Label _note = new() { AutoSize = true, Font = Theme.Small, ForeColor = Theme.Muted };

    public CountTile(string title)
    {
        Card = new Card { Padding = new Padding(16, 12, 16, 12) };
        Card.AddRow(new Label { Text = title, AutoSize = true, Font = Theme.Strong, ForeColor = Theme.Text });
        Card.AddRow(_count);
        Card.AddRow(_note);
        Card.AddRow(Show);
    }

    public Card Card { get; }

    public LinkLabel Show { get; } = new() { Text = "Show these", AutoSize = true, Margin = new Padding(0, 6, 0, 0) };

    public void Set(int count, string note)
    {
        _count.Text = count.ToString(System.Globalization.CultureInfo.CurrentCulture);
        _note.Text = note;
        Show.Visible = count > 0;
    }
}
