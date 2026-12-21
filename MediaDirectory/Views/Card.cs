using System.Drawing.Drawing2D;

namespace MediaDirectory;

/// <summary>A white rounded box with a thin border that stacks its controls top to bottom and sizes to them.</summary>
internal sealed class Card : TableLayoutPanel
{
    public Card()
    {
        ColumnCount = 1;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        Padding = new Padding(18, 14, 18, 14);
        Margin = new Padding(0, 0, 0, 16);
        BackColor = Theme.Card;
        DoubleBuffered = true;
    }

    /// <summary>Adds one row that fills the width.</summary>
    public T AddRow<T>(T control) where T : Control
    {
        control.Dock = control.Dock == DockStyle.None ? DockStyle.Fill : control.Dock;
        Controls.Add(control);
        return control;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Content);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        float radius = LogicalToDeviceUnits(8);
        using GraphicsPath path = Theme.RoundedRectangle(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), radius);
        using var fill = new SolidBrush(BackColor);
        using var border = new Pen(Theme.Border);
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(border, path);
    }
}
