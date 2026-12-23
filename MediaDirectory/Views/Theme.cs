using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace MediaDirectory;

/// <summary>Colours, fonts and the few control styles of the main window (a light Windows 11 look).</summary>
internal static class Theme
{
    public static readonly Color Accent = Color.FromArgb(0x00, 0x5F, 0xB8);
    public static readonly Color AccentHover = Color.FromArgb(0x19, 0x6E, 0xBF);
    public static readonly Color NavBackground = Color.FromArgb(0xF3, 0xF3, 0xF3);
    public static readonly Color NavSelected = Color.FromArgb(0xE5, 0xE5, 0xE5);
    public static readonly Color NavHover = Color.FromArgb(0xEA, 0xEA, 0xEA);
    public static readonly Color Content = Color.FromArgb(0xFB, 0xFB, 0xFB);
    public static readonly Color Card = Color.White;
    public static readonly Color Border = Color.FromArgb(0xE5, 0xE5, 0xE5);
    public static readonly Color Separator = Color.FromArgb(0xF0, 0xF0, 0xF0);
    public static readonly Color Text = Color.FromArgb(0x1B, 0x1B, 0x1B);
    public static readonly Color Muted = Color.FromArgb(0x5C, 0x5C, 0x5C);
    public static readonly Color ChipBackground = Color.FromArgb(0xF0, 0xF0, 0xF0);
    public static readonly Color Good = Color.FromArgb(0x0E, 0x70, 0x0E);
    public static readonly Color Warning = Color.FromArgb(0x9D, 0x5D, 0x00);

    public static readonly Font Body = new("Segoe UI", 10f);
    public static readonly Font Small = new("Segoe UI", 9f);
    public static readonly Font Strong = new("Segoe UI Semibold", 10f);
    public static readonly Font Heading = new("Segoe UI Semibold", 11.5f);
    public static readonly Font Title = new("Segoe UI Semibold", 20f);
    public static readonly Font Mono = new("Consolas", 9f);

    /// <summary>Windows 11 icon font, or the Windows 10 one; both share the code points used here.</summary>
    public static readonly Font Icons = new(IconFamily(), 12f);

    public const string GlyphSort = "\uE8B7";     // folder
    public const string GlyphCopies = "\uE8C8";   // copy
    public const string GlyphVideo = "\uE714";    // video
    public const string GlyphSettings = "\uE713"; // gear

    public static Label TitleLabel(string text) =>
        new() { Text = text, Font = Title, ForeColor = Text, AutoSize = true, Margin = new Padding(0, 0, 0, 4) };

    public static Label MutedLabel(string text, Font? font = null) =>
        new() { Text = text, Font = font ?? Body, ForeColor = Muted, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 2) };

    public static Label HeadingLabel(string text) =>
        new() { Text = text, Font = Heading, ForeColor = Text, AutoSize = true, Margin = new Padding(0, 0, 0, 6) };

    /// <summary>A small grey tag with a folder name, as on the sort options.</summary>
    public static Label Chip(string text) =>
        new()
        {
            Text = text,
            Font = Mono,
            ForeColor = Text,
            BackColor = ChipBackground,
            AutoSize = true,
            Padding = new Padding(6, 3, 6, 3),
            Anchor = AnchorStyles.Right,
            Margin = new Padding(12, 0, 0, 0),
        };

    public static Button PrimaryButton(string text)
    {
        var button = new Button
        {
            Text = text,
            Font = Strong,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlatStyle = FlatStyle.Flat,
            BackColor = Accent,
            ForeColor = Color.White,
            Padding = new Padding(14, 4, 14, 4),
            MinimumSize = new Size(0, 36),
            UseVisualStyleBackColor = false,
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = AccentHover;
        button.EnabledChanged += (_, _) => button.BackColor = button.Enabled ? Accent : Color.FromArgb(0xC8, 0xC8, 0xC8);
        return button;
    }

    public static Button SecondaryButton(string text) =>
        new()
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(0, 32),
            Padding = new Padding(10, 0, 10, 0),
            UseVisualStyleBackColor = true,
        };

    /// <summary>A one-pixel line across a stacked layout.</summary>
    public static Panel Line(Color color) =>
        new() { Height = 1, Dock = DockStyle.Fill, BackColor = color, Margin = new Padding(0, 4, 0, 4) };

    public static GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static string IconFamily()
    {
        using var installed = new InstalledFontCollection();
        return installed.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
    }
}
