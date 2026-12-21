using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace MediaDirectory;

/// <summary>A thin rounded progress bar in the accent colour; while <see cref="Indeterminate"/> a short piece slides along it.</summary>
internal sealed class ThinProgressBar : Control
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 30 };
    private int _value;
    private int _maximum = 100;
    private bool _indeterminate;
    private float _offset;

    public ThinProgressBar()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Height = 6;
        Dock = DockStyle.Fill;
        Margin = new Padding(0, 6, 0, 6);
        AccessibleRole = AccessibleRole.ProgressBar;
        _timer.Tick += (_, _) =>
        {
            _offset = (_offset + 0.015f) % 1.3f;
            Invalidate();
        };
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Maximum
    {
        get => _maximum;
        set
        {
            _maximum = Math.Max(1, value);
            UpdateAccessibility();
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Value
    {
        get => _value;
        set
        {
            _value = Math.Clamp(value, 0, _maximum);
            UpdateAccessibility();
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Indeterminate
    {
        get => _indeterminate;
        set
        {
            _indeterminate = value;
            _timer.Enabled = value && Visible;
            UpdateAccessibility();
            Invalidate();
        }
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        _timer.Enabled = _indeterminate && Visible;
        base.OnVisibleChanged(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float radius = Height / 2f;
        var track = new RectangleF(0, 0, Width - 1, Height - 1);
        using (GraphicsPath path = Theme.RoundedRectangle(track, radius))
        using (var brush = new SolidBrush(Theme.Border))
        {
            g.FillPath(brush, path);
        }

        RectangleF fill;
        if (_indeterminate)
        {
            float width = track.Width * 0.3f;
            float x = (_offset - 0.3f) * track.Width;
            fill = RectangleF.Intersect(new RectangleF(x, 0, width, track.Height), track);
        }
        else
        {
            fill = new RectangleF(0, 0, track.Width * _value / _maximum, track.Height);
        }

        if (fill.Width >= Height)
        {
            using GraphicsPath path = Theme.RoundedRectangle(fill, radius);
            using var brush = new SolidBrush(Theme.Accent);
            g.FillPath(brush, path);
        }
    }

    private void UpdateAccessibility() =>
        AccessibleDescription = _indeterminate ? "Working" : $"{100 * _value / _maximum}%";
}
