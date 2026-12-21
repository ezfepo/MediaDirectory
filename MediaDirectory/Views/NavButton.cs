using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace MediaDirectory;

/// <summary>One entry of the side menu: an icon and a name, grey when selected, with the accent bar on its left.</summary>
internal sealed class NavButton : Button
{
    private bool _selected;
    private bool _hover;

    public NavButton(string text, string glyph)
    {
        Text = text;
        Glyph = glyph;
        AccessibleName = text;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Height = 40;
        Dock = DockStyle.Top;
        Margin = new Padding(0, 0, 0, 4);
        Cursor = Cursors.Hand;
        TextAlign = ContentAlignment.MiddleLeft;
        SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
    }

    public string Glyph { get; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Selected
    {
        get => _selected;
        set
        {
            _selected = value;
            AccessibleDescription = value ? "Current section" : null;
            Invalidate();
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.NavBackground);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var bounds = new RectangleF(0, 0, Width - 1, Height - 1);
        if (_selected || _hover)
        {
            using GraphicsPath path = Theme.RoundedRectangle(bounds, LogicalToDeviceUnits(6));
            using var fill = new SolidBrush(_selected ? Theme.NavSelected : Theme.NavHover);
            g.FillPath(fill, path);
        }

        if (_selected)
        {
            float barHeight = Height * 0.4f;
            var bar = new RectangleF(0, (Height - barHeight) / 2, LogicalToDeviceUnits(3), barHeight);
            using GraphicsPath barPath = Theme.RoundedRectangle(bar, bar.Width / 2);
            using var accent = new SolidBrush(Theme.Accent);
            g.FillPath(accent, barPath);
        }

        int left = LogicalToDeviceUnits(14);
        int iconWidth = LogicalToDeviceUnits(30);
        TextRenderer.DrawText(g, Glyph, Theme.Icons, new Rectangle(left, 0, iconWidth, Height), Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, Text, _selected ? Theme.Strong : Theme.Body,
            new Rectangle(left + iconWidth, 0, Width - left - iconWidth, Height), Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);

        if (Focused && ShowFocusCues)
        {
            ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -2, -2));
        }
    }
}
