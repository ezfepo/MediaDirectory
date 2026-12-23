using System.Drawing;

namespace MediaDirectory.Tests;

public class ThemeTests
{
    public static TheoryData<string> Palettes => new() { "Light", "Dark" };

    private static Palette Named(string name) => name == "Dark" ? Palette.Dark : Palette.Light;

    [Theory]
    [MemberData(nameof(Palettes))]
    public void Every_role_has_its_own_colour_so_a_look_can_be_swapped_for_the_other(string name)
    {
        Palette palette = Named(name);

        Assert.Equal(palette.Backgrounds.Count, palette.Backgrounds.Select(c => c.ToArgb()).Distinct().Count());
        Assert.Equal(palette.Texts.Count, palette.Texts.Select(c => c.ToArgb()).Distinct().Count());
        // A control left with the system colour of buttons must not be taken for one of ours.
        Assert.DoesNotContain(SystemColors.Control.ToArgb(), palette.Backgrounds.Select(c => c.ToArgb()));
    }

    [Theory]
    [MemberData(nameof(Palettes))]
    public void Text_is_readable_on_every_background_it_is_used_on(string name)
    {
        Palette p = Named(name);
        Color[] surfaces = [p.Content, p.Card, p.NavBackground, p.NavSelected];

        foreach (Color surface in surfaces)
        {
            Assert.True(Palette.Contrast(p.Text, surface) >= 7, $"{name} text on {surface}");
            foreach (Color text in new[] { p.Muted, p.Link, p.VisitedLink, p.Good, p.Warning })
            {
                Assert.True(Palette.Contrast(text, surface) >= 4.5, $"{name} {text} on {surface}");
            }
        }

        Assert.True(Palette.Contrast(p.Muted, p.ChipBackground) >= 4.5);
        Assert.True(Palette.Contrast(p.Text, p.ChipBackground) >= 4.5);
        Assert.True(Palette.Contrast(p.OnAccent, p.Accent) >= 4.5);
    }

    [Fact]
    public void A_colour_becomes_the_same_role_of_the_other_look()
    {
        Assert.Equal(Palette.Dark.Card, Palette.Swap(Palette.Light.Card, Palette.Light.Backgrounds, Palette.Dark.Backgrounds));
        Assert.Equal(Palette.Light.Muted, Palette.Swap(Palette.Dark.Muted, Palette.Dark.Texts, Palette.Light.Texts));
        Assert.Equal(Color.White.ToArgb(), Palette.Swap(Color.White, Palette.Light.Texts, Palette.Dark.Texts).ToArgb()); // white on the accent stays
        Assert.Equal(Color.Transparent, Palette.Swap(Color.Transparent, Palette.Light.Backgrounds, Palette.Dark.Backgrounds));
    }

    [Fact]
    public void Contrast_runs_from_1_to_21()
    {
        Assert.Equal(21, Palette.Contrast(Color.Black, Color.White), 1);
        Assert.Equal(1, Palette.Contrast(Color.Gray, Color.Gray), 3);
    }

    [Theory]
    [InlineData("System", true, false)]
    [InlineData("System", false, true)]
    [InlineData("Light", false, false)]
    [InlineData("Dark", true, true)]
    public void The_look_is_the_persons_choice_or_windows_app_mode(string appearance, bool windowsLight, bool dark) =>
        Assert.Equal(dark, Theme.ShouldBeDark(Enum.Parse<Appearance>(appearance), windowsLight));

    [Fact]
    public void The_look_is_kept_in_the_settings_by_name_and_defaults_to_windows()
    {
        using var temp = new TempFolder();
        string path = temp.Combine("settings.json");

        Assert.Equal(Appearance.System, new AppSettings().Appearance);
        Assert.True(new AppSettings { Appearance = Appearance.Dark }.Save(path));
        Assert.Contains("\"Dark\"", File.ReadAllText(path));
        Assert.Equal(Appearance.Dark, AppSettings.Load(path).Appearance);

        File.WriteAllText(path, """{ "Appearance": 7 }""");
        Assert.Equal(Appearance.System, AppSettings.Load(path).Appearance);
    }
    [Fact]
    public void A_windows_contrast_theme_gives_its_own_colours_with_every_role_still_apart()
    {
        // "Night sky": black window, white text, a yellow-green highlight, a cyan link.
        var night = new Dictionary<KnownColor, Color>
        {
            [KnownColor.Window] = Color.FromArgb(0, 0, 0),
            [KnownColor.WindowText] = Color.FromArgb(255, 255, 255),
            [KnownColor.Highlight] = Color.FromArgb(26, 235, 255),
            [KnownColor.HighlightText] = Color.FromArgb(0, 0, 0),
            [KnownColor.GrayText] = Color.FromArgb(63, 242, 63),
            [KnownColor.HotTrack] = Color.FromArgb(255, 255, 0),
        };

        Palette p = Palette.HighContrast(k => night[k]);

        Assert.Equal(Color.FromArgb(255, 255, 255), p.Text);
        Assert.Equal(Color.FromArgb(0, 0, 0), p.NavBackground);
        Assert.Equal(Color.FromArgb(26, 235, 255), p.Accent);
        Assert.Equal(Color.FromArgb(255, 255, 0), p.Link);
        Assert.Equal(p.Backgrounds.Count, p.Backgrounds.Select(c => c.ToArgb()).Distinct().Count());
        Assert.Equal(p.Texts.Count, p.Texts.Select(c => c.ToArgb()).Distinct().Count());
        Assert.All(p.Backgrounds.Skip(2).Where(c => c.R < 20), c => Assert.True(c.R <= 10)); // the shades stay near black
        Assert.True(Palette.Contrast(p.Muted, p.Card) > 15);
    }

    [Fact]
    public void Colours_that_repeat_are_moved_apart_by_a_shade()
    {
        Color[] same = [.. Enumerable.Repeat(Color.FromArgb(255, 255, 255), 6)];

        Color[] unique = Palette.Unique(same);

        Assert.Equal(6, unique.Select(c => c.ToArgb()).Distinct().Count());
        Assert.Equal(Color.FromArgb(255, 255, 255).ToArgb(), unique[0].ToArgb());
        Assert.All(unique, c => Assert.True(c.R >= 250));
    }
}
