using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace MediaDirectory;

/// <summary>
/// One entry of the side menu: an icon and a name, grey when selected, with the accent bar on its left; on its right a
/// count (<see cref="Badge"/>, such as files waiting for review) or a dot (<see cref="Dot"/>: something ended there).
/// </summary>
internal sealed class NavButton : Button
{
    private bool _selected;
    private bool _hover;
    private string? _badge;
    private bool _dot;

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
            Describe();
            Invalidate();
        }
    }

    /// <summary>A short count shown on the right, or null.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? Badge
    {
        get => _badge;
        set
        {
            _badge = string.IsNullOrEmpty(value) ? null : value;
            Describe();
            Invalidate();
        }
    }

    /// <summary>A dot on the right: something ended in this section while another one was shown.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Dot
    {
        get => _dot;
        set
        {
            _dot = value;
            Describe();
            Invalidate();
        }
    }

    /// <summary>What a screen reader says besides the name.</summary>
    private void Describe() => AccessibleDescription = string.Join(", ", new[]
    {
        _selected ? "Current section" : null,
        _badge is null ? null : $"{_badge} waiting",
        _dot ? "Finished" : null,
    }.Where(s => s is not null)) is { Length: > 0 } text ? text : null;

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
        int right = Width - LogicalToDeviceUnits(10);
        if (_badge is not null)
        {
            Size text = TextRenderer.MeasureText(g, _badge, Theme.Small, Size.Empty, TextFormatFlags.NoPadding);
            int pad = LogicalToDeviceUnits(7);
            var pill = new Rectangle(right - text.Width - (2 * pad), (Height - text.Height - LogicalToDeviceUnits(4)) / 2,
                text.Width + (2 * pad), text.Height + LogicalToDeviceUnits(4));
            using (GraphicsPath pillPath = Theme.RoundedRectangle(pill, pill.Height / 2f))
            using (var fill = new SolidBrush(Theme.Accent))
            {
                g.FillPath(fill, pillPath);
            }

            TextRenderer.DrawText(g, _badge, Theme.Small, pill, Theme.OnAccent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            right = pill.Left - LogicalToDeviceUnits(6);
        }
        else if (_dot)
        {
            int size = LogicalToDeviceUnits(8);
            using var fill = new SolidBrush(Theme.Good);
            g.FillEllipse(fill, right - size, (Height - size) / 2, size, size);
            right -= size + LogicalToDeviceUnits(6);
        }

        TextRenderer.DrawText(g, Glyph, Theme.Icons, new Rectangle(left, 0, iconWidth, Height), Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, Text, _selected ? Theme.Strong : Theme.Body,
            new Rectangle(left + iconWidth, 0, Math.Max(0, right - left - iconWidth), Height), Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);

        if (Focused && ShowFocusCues)
        {
            ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -2, -2));
        }
    }
}
