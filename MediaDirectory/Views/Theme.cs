using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MediaDirectory;

/// <summary>Light, dark, or whatever Windows uses for apps (Settings › Personalization › Colors).</summary>
internal enum Appearance { System, Light, Dark }

/// <summary>
/// The colours of one look. Each background and each text colour is different from the others of its kind, in both
/// palettes, so a control's colour says which role it plays and can be swapped for the same role of the other palette.
/// </summary>
internal sealed record Palette(
    Color Accent,
    Color AccentHover,
    Color OnAccent,
    Color Disabled,
    Color NavBackground,
    Color NavSelected,
    Color NavHover,
    Color Content,
    Color Card,
    Color Border,
    Color Separator,
    Color ChipBackground,
    Color Text,
    Color Muted,
    Color Link,
    Color VisitedLink,
    Color Good,
    Color Warning)
{
    /// <summary>The Windows 11 light look.</summary>
    public static Palette Light { get; } = new(
        Accent: Color.FromArgb(0x00, 0x5F, 0xB8),
        AccentHover: Color.FromArgb(0x19, 0x6E, 0xBF),
        OnAccent: Color.FromArgb(0xFF, 0xFF, 0xFF),
        Disabled: Color.FromArgb(0xC8, 0xC8, 0xC8),
        NavBackground: Color.FromArgb(0xF3, 0xF3, 0xF3),
        NavSelected: Color.FromArgb(0xE6, 0xE6, 0xE6),
        NavHover: Color.FromArgb(0xEA, 0xEA, 0xEA),
        Content: Color.FromArgb(0xFB, 0xFB, 0xFB),
        Card: Color.FromArgb(0xFF, 0xFF, 0xFF),
        Border: Color.FromArgb(0xE5, 0xE5, 0xE5),
        Separator: Color.FromArgb(0xEF, 0xEF, 0xEF), // not F0F0F0, the system colour of buttons
        ChipBackground: Color.FromArgb(0xED, 0xED, 0xED),
        Text: Color.FromArgb(0x1B, 0x1B, 0x1B),
        Muted: Color.FromArgb(0x5C, 0x5C, 0x5C),
        Link: Color.FromArgb(0x00, 0x5F, 0xB8),
        VisitedLink: Color.FromArgb(0x6B, 0x2F, 0xA0),
        Good: Color.FromArgb(0x0E, 0x70, 0x0E),
        Warning: Color.FromArgb(0x8A, 0x53, 0x00)); // 4.5:1 or better on every light surface

    /// <summary>The Windows 11 dark look.</summary>
    public static Palette Dark { get; } = new(
        Accent: Color.FromArgb(0x00, 0x5F, 0xB8),
        AccentHover: Color.FromArgb(0x19, 0x75, 0xC5),
        OnAccent: Color.FromArgb(0xFF, 0xFF, 0xFF),
        Disabled: Color.FromArgb(0x45, 0x45, 0x45),
        NavBackground: Color.FromArgb(0x20, 0x20, 0x20),
        NavSelected: Color.FromArgb(0x2D, 0x2D, 0x2D),
        NavHover: Color.FromArgb(0x29, 0x29, 0x29),
        Content: Color.FromArgb(0x1A, 0x1A, 0x1A),
        Card: Color.FromArgb(0x2B, 0x2B, 0x2B),
        Border: Color.FromArgb(0x3A, 0x3A, 0x3A),
        Separator: Color.FromArgb(0x33, 0x33, 0x33),
        ChipBackground: Color.FromArgb(0x40, 0x40, 0x40),
        Text: Color.FromArgb(0xF3, 0xF3, 0xF3),
        Muted: Color.FromArgb(0xC5, 0xC5, 0xC5),
        Link: Color.FromArgb(0x60, 0xCD, 0xFF),
        VisitedLink: Color.FromArgb(0xD2, 0xA8, 0xFF),
        Good: Color.FromArgb(0x6C, 0xCB, 0x5F),
        Warning: Color.FromArgb(0xFF, 0xC8, 0x3D));

    /// <summary>
    /// The colours of a Windows contrast theme (Settings › Accessibility › Contrast themes), from its system colours:
    /// <paramref name="system"/> gives them (Window, WindowText, Highlight, HighlightText, GrayText, HotTrack). Roles that
    /// share a colour there are told apart by a shade nobody sees, so the window can still be recoloured by role.
    /// </summary>
    public static Palette HighContrast(Func<KnownColor, Color> system)
    {
        Color window = Plain(system(KnownColor.Window));
        Color text = Plain(system(KnownColor.WindowText));
        Color highlight = Plain(system(KnownColor.Highlight));
        Color gray = Plain(system(KnownColor.GrayText));
        Color link = Plain(system(KnownColor.HotTrack));

        // Backgrounds and texts, each in the order of Backgrounds and Texts below, made unique within their kind.
        Color[] back = Unique([highlight, gray, window, window, window, window, window, text, gray, window]);
        Color[] fore = Unique([text, text, link, link, text, text]);
        return new(
            Accent: back[0], AccentHover: back[0], OnAccent: Plain(system(KnownColor.HighlightText)), Disabled: back[1],
            NavBackground: back[2], NavSelected: back[3], NavHover: back[4], Content: back[5], Card: back[6],
            Border: back[7], Separator: back[8], ChipBackground: back[9],
            Text: fore[0], Muted: fore[1], Link: fore[2], VisitedLink: fore[3], Good: fore[4], Warning: fore[5]);

        static Color Plain(Color c) => Color.FromArgb(c.ToArgb()); // a value, not a named system colour
    }

    /// <summary>The same colours, each one that repeats an earlier one moved a step toward grey until it is unique.</summary>
    internal static Color[] Unique(Color[] colors)
    {
        HashSet<int> used = [];
        var result = new Color[colors.Length];
        for (int i = 0; i < colors.Length; i++)
        {
            Color c = colors[i];
            for (int step = 1; !used.Add(c.ToArgb()); step++)
            {
                c = Toward(colors[i], step);
            }

            result[i] = c;
        }

        return result;

        // A few steps from the original, toward the middle, so the colour looks the same.
        static Color Toward(Color c, int step) => Color.FromArgb(c.A, Move(c.R, step), Move(c.G, step), Move(c.B, step));

        static int Move(int v, int step) => v >= 128 ? v - step : v + step;
    }

    /// <summary>The colours a control's background can have, by role.</summary>
    public IReadOnlyList<Color> Backgrounds =>
        [Accent, Disabled, NavBackground, NavSelected, NavHover, Content, Card, Border, Separator, ChipBackground];

    /// <summary>The colours a control's text can have, by role (white on the accent never changes).</summary>
    public IReadOnlyList<Color> Texts => [Text, Muted, Link, VisitedLink, Good, Warning];

    /// <summary>The same role in <paramref name="to"/>, or the colour itself when it plays no role here.</summary>
    public static Color Swap(Color color, IReadOnlyList<Color> from, IReadOnlyList<Color> to)
    {
        for (int i = 0; i < from.Count; i++)
        {
            if (from[i].ToArgb() == color.ToArgb())
            {
                return to[i];
            }
        }

        return color;
    }

    /// <summary>WCAG contrast ratio of two colours, 1 to 21 (4.5 is the least for body text).</summary>
    public static double Contrast(Color a, Color b)
    {
        double la = Luminance(a);
        double lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);

        static double Luminance(Color c) => (0.2126 * Channel(c.R)) + (0.7152 * Channel(c.G)) + (0.0722 * Channel(c.B));

        static double Channel(byte value)
        {
            double v = value / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
    }
}

/// <summary>Colours, fonts and the few control styles of the main window (a Windows 11 look, light or dark).</summary>
internal static class Theme
{
    private const int DwmUseImmersiveDarkMode = 20;

    /// <summary>The palette in use.</summary>
    public static Palette Current { get; private set; } = Palette.Light;

    public static bool IsDark => Current == Palette.Dark;

    /// <summary>Raised after <see cref="Switch"/> changed the look, for what draws pictures with the colours.</summary>
    public static event EventHandler? Changed;

    public static Color Accent => Current.Accent;
    public static Color AccentHover => Current.AccentHover;
    public static Color OnAccent => Current.OnAccent;
    public static Color NavBackground => Current.NavBackground;
    public static Color NavSelected => Current.NavSelected;
    public static Color NavHover => Current.NavHover;
    public static Color Content => Current.Content;
    public static Color Card => Current.Card;
    public static Color Border => Current.Border;
    public static Color Separator => Current.Separator;
    public static Color Text => Current.Text;
    public static Color Muted => Current.Muted;
    public static Color ChipBackground => Current.ChipBackground;
    public static Color Good => Current.Good;
    public static Color Warning => Current.Warning;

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
    public const string GlyphReview = "\uE721";   // magnifier
    public const string GlyphActivity = "\uE81C"; // history
    public const string GlyphSettings = "\uE713"; // gear

    /// <summary>Whether the look is dark: the person's choice, or Windows' app mode when they left it to Windows.</summary>
    public static bool ShouldBeDark(Appearance appearance, bool windowsAppsUseLight) => appearance switch
    {
        Appearance.Light => false,
        Appearance.Dark => true,
        _ => !windowsAppsUseLight,
    };

    /// <summary>Windows' "Choose your app mode"; light when it cannot be read (older Windows, no such value).</summary>
    public static bool WindowsAppsUseLight()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not int value || value != 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return true;
        }
    }

    /// <summary>
    /// Picks the palette before any window exists, and tells Windows Forms to draw its own parts (scroll bars, check
    /// boxes, text boxes, menus, title bar) in the same mode.
    /// </summary>
    public static void Start(Appearance appearance)
    {
        Current = Pick(appearance);
        Application.SetColorMode(IsDark ? SystemColorMode.Dark : SystemColorMode.Classic);
    }

    /// <summary>Whether Windows has a contrast theme on: then its colours are used, whatever Appearance says.</summary>
    public static bool HighContrast => SystemInformation.HighContrast;

    /// <summary>The palette for the person's choice; a Windows contrast theme comes first (accessibility).</summary>
    private static Palette Pick(Appearance appearance)
    {
        if (HighContrast)
        {
            Application.SetColorMode(SystemColorMode.Classic); // so the system colours are the contrast theme's own
            return Palette.HighContrast(Color.FromKnownColor);
        }

        return ShouldBeDark(appearance, WindowsAppsUseLight()) ? Palette.Dark : Palette.Light;
    }

    /// <summary>
    /// Switches to the look <paramref name="appearance"/> asks for, recolouring <paramref name="window"/> and everything
    /// in it on the spot; false when it already had that look.
    /// </summary>
    public static bool Switch(Form window, Appearance appearance)
    {
        Palette next = Pick(appearance);
        if (next == Current)
        {
            return false;
        }

        Palette previous = Current;
        Current = next;
        Application.SetColorMode(IsDark ? SystemColorMode.Dark : SystemColorMode.Classic);
        window.SuspendLayout();
        Recolor(window, previous);
        // Windows draws its own controls in the mode they were created in: create those again.
        RecreateNative(window);
        window.ResumeLayout(true);
        UseDarkTitleBar(window);
        window.Invalidate(true);
        Changed?.Invoke(null, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Gives every control under <paramref name="root"/> the colours of the current palette for the roles it had in
    /// <paramref name="previous"/>; links and lists get their colours set outright. With the same palette, it only does that.
    /// </summary>
    public static void Recolor(Control root, Palette previous)
    {
        // Set only when it changes: a colour taken from the parent (already recoloured) is left to follow it.
        Color back = Palette.Swap(root.BackColor, previous.Backgrounds, Current.Backgrounds);
        if (back != root.BackColor)
        {
            root.BackColor = back;
        }

        Color fore = Palette.Swap(root.ForeColor, previous.Texts, Current.Texts);
        if (fore != root.ForeColor)
        {
            root.ForeColor = fore;
        }

        switch (root)
        {
            case LinkLabel link:
                link.LinkColor = link.ActiveLinkColor = Current.Link;
                link.VisitedLinkColor = Current.VisitedLink;
                link.DisabledLinkColor = Current.Muted;
                break;
            case DataGridView grid:
                StyleGrid(grid);
                break;
            case Button { FlatStyle: FlatStyle.Flat } button:
                button.FlatAppearance.MouseOverBackColor = Current.AccentHover;
                break;
            case TextBoxBase or ComboBox or NumericUpDown or ListBox:
                root.BackColor = Current.Card;
                root.ForeColor = Current.Text;
                break;
        }

        foreach (Control child in root.Controls)
        {
            Recolor(child, previous);
        }
    }

    /// <summary>
    /// Creates again the window of every control Windows draws itself (buttons, check boxes, lists, text boxes, scroll
    /// bars), so it takes the current mode; their text, items, selection and checks are kept.
    /// </summary>
    private static void RecreateNative(Control root)
    {
        List<Control> native = [];
        Collect(root);
        foreach (Control control in native)
        {
            RecreateHandle.Invoke(control, null);
        }

        void Collect(Control control)
        {
            foreach (Control child in control.Controls)
            {
                if (child.IsHandleCreated && child is ButtonBase { FlatStyle: not FlatStyle.Flat } or ComboBox or TextBoxBase
                        or NumericUpDown or DataGridView or ListBox or ScrollableControl { AutoScroll: true })
                {
                    native.Add(child);
                }

                Collect(child);
            }
        }
    }

    private static readonly System.Reflection.MethodInfo RecreateHandle =
        typeof(Control).GetMethod("RecreateHandle", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

    /// <summary>The colours of a list: card background, text colour, the selection as in the menu.</summary>
    public static void StyleGrid(DataGridView grid)
    {
        grid.BackgroundColor = Current.Card;
        grid.GridColor = Current.Separator;
        grid.DefaultCellStyle.BackColor = Current.Card;
        grid.DefaultCellStyle.ForeColor = Current.Text;
        grid.DefaultCellStyle.SelectionBackColor = Current.NavSelected;
        grid.DefaultCellStyle.SelectionForeColor = Current.Text;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Current.Card;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Current.Text;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Current.Card;
        grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = Current.Text;
        grid.EnableHeadersVisualStyles = false;
    }

    /// <summary>A dark title bar in the dark look (Windows 10 2004 and later; ignored elsewhere).</summary>
    public static void UseDarkTitleBar(Form window)
    {
        if (!window.IsHandleCreated)
        {
            return;
        }

        int dark = IsDark ? 1 : 0;
        _ = DwmSetWindowAttribute(window.Handle, DwmUseImmersiveDarkMode, ref dark, sizeof(int));
    }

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
            ForeColor = OnAccent,
            Padding = new Padding(14, 4, 14, 4),
            MinimumSize = new Size(0, 36),
            UseVisualStyleBackColor = false,
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = AccentHover;
        button.EnabledChanged += (_, _) => button.BackColor = button.Enabled ? Accent : Current.Disabled;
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

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    private static string IconFamily()
    {
        using var installed = new InstalledFontCollection();
        return installed.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
    }
}
