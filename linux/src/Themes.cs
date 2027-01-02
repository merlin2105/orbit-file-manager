using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace Orbit;

/// <summary>
/// A theme is a small raw palette. Every UI brush (the "tokens") is derived from it and written into
/// Application.Resources; the UI uses DynamicResource, so Apply() restyles the running app instantly.
/// (Same palettes and token formulas as the Windows app.)
/// </summary>
public sealed record ThemeDef(
    string Name, string Description, bool IsLight,
    string Base, string Mantle, string Crust,
    string Surface0, string Surface1, string Surface2,
    string Text, string Subtext, string Accent, string Lavender,
    string AccentMid = null, string AccentEnd = null)
{
    /// <summary>Single tokens with a colour of their own instead of the derived one (only in the user's own themes).</summary>
    public Dictionary<string, string> Areas { get; init; }
}

public static partial class Themes
{
    public static readonly (string Title, ThemeDef[] Items)[] Groups =
    {
        ("Merlin", new ThemeDef[]
        {
            new("Merlin Dark", "Twilight slate, cyan & violet (default)", false,
                "#1F2430", "#1C212B", "#171B24", "#242936", "#2F3545", "#3E4555", "#E6ECFF", "#9AA7C4", "#38BDF8", "#C084FC",
                "#818CF8", "#C084FC"),
            new("Merlin Light", "Frosted aurora pearl, indigo & sky", true,
                "#F3F6FC", "#E8EEF8", "#D7E0F0", "#DCE4F3", "#C4D0E6", "#9EB0CF", "#151B2E", "#526283", "#0284C7", "#7C3AED",
                "#4F46E5", "#9333EA"),
        }),
        ("Community favourites", new ThemeDef[]
        {
            new("Catppuccin Mocha", "Warm pastel dark", false,
                "#1E1E2E", "#181825", "#11111B", "#313244", "#45475A", "#585B70", "#CDD6F4", "#A6ADC8", "#CBA6F7", "#B4BEFE"),
            new("Catppuccin Latte", "Soft cream light", true,
                "#EFF1F5", "#E6E9EF", "#DCE0E8", "#CCD0DA", "#BCC0CC", "#ACB0BE", "#4C4F69", "#6C6F85", "#8839EF", "#7287FD"),
            new("Tokyo Night", "Deep indigo, electric blue", false,
                "#1A1B26", "#16161E", "#101014", "#292E42", "#3B4261", "#545C7E", "#C0CAF5", "#A9B1D6", "#7AA2F7", "#BB9AF7"),
            new("Gruvbox Dark", "Retro charcoal, orange", false,
                "#282828", "#1D2021", "#141617", "#3C3836", "#504945", "#665C54", "#EBDBB2", "#BDAE93", "#FE8019", "#FABD2F"),
            new("Gruvbox Light", "Retro parchment, amber", true,
                "#FBF1C7", "#F2E5BC", "#EBDBB2", "#D5C4A1", "#BDAE93", "#A89984", "#3C3836", "#665C54", "#AF3A03", "#B57614"),
            new("Everforest", "Muted forest green", false,
                "#2D353B", "#232A2E", "#1E2326", "#343F44", "#475258", "#4F585E", "#D3C6AA", "#9DA9A0", "#A7C080", "#83C092"),
            new("Kanagawa", "Sumi ink, wave blue", false,
                "#1F1F28", "#181820", "#16161D", "#2A2A37", "#363646", "#54546D", "#DCD7BA", "#A6A69C", "#7E9CD8", "#DCA561"),
            new("Rosé Pine", "Soft warm dark", false,
                "#191724", "#1F1D2E", "#121019", "#26233A", "#403D52", "#524F67", "#E0DEF4", "#908CAA", "#C4A7E7", "#EBBCBA"),
            new("Nord", "Cool arctic blue", false,
                "#2E3440", "#292E39", "#242933", "#3B4252", "#434C5E", "#4C566A", "#ECEFF4", "#A3ADBF", "#88C0D0", "#81A1C1"),
        }),
        ("Editor classics", new ThemeDef[]
        {
            new("One Dark Pro", "Cool grey, sky blue", false,
                "#282C34", "#21252B", "#1B1F23", "#2C313A", "#3E4451", "#4B5263", "#ABB2BF", "#828997", "#61AFEF", "#E06C75"),
            new("Monokai Pro", "Warm charcoal, neon yellow", false,
                "#2D2A2E", "#221F22", "#19181A", "#403E41", "#5B595C", "#727072", "#FCFCFA", "#A9A7A9", "#FFD866", "#FF6188"),
            new("Solarized Dark", "Teal slate, low glare", false,
                "#002B36", "#00252F", "#001E26", "#073642", "#0E4654", "#586E75", "#93A1A1", "#839496", "#268BD2", "#2AA198"),
            new("Solarized Light", "Warm parchment", true,
                "#FDF6E3", "#EEE8D5", "#E4DCC4", "#E0D9C3", "#D3CBB2", "#93A1A1", "#073642", "#586E75", "#268BD2", "#2AA198"),
            new("Ayu Dark", "Obsidian, tangerine", false,
                "#0B0E14", "#0D1017", "#07090D", "#131721", "#1E232D", "#2D3640", "#BFBDB6", "#8A8F98", "#FF8F40", "#E6B450"),
            new("Ayu Mirage", "Twilight, orange", false,
                "#1F2430", "#1C212B", "#171B24", "#242936", "#2F3545", "#3E4555", "#CCCAC2", "#8A9199", "#FFAD66", "#FFCC66"),
        }),
    };

    /// <summary>Every fixed theme. The wallpaper theme is built on demand (<see cref="WallpaperTheme"/>).</summary>
    public static readonly ThemeDef[] BuiltIn = Groups.SelectMany(g => g.Items).ToArray();

    public const string WallpaperName = "System / Wallpaper";
    public static ThemeDef Current { get; private set; } = BuiltIn[0];
    public static event Action Changed;

    public static ThemeDef Find(string name) =>
        Draft != null && string.Equals(name, Draft.Name, StringComparison.OrdinalIgnoreCase) ? Draft :
        string.Equals(name, WallpaperName, StringComparison.OrdinalIgnoreCase) ? WallpaperTheme.Build() :
        All.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) ?? BuiltIn[0];

    public static Color C(string hex) => Color.Parse(hex);

    /// <summary>The colour of every token. Where the theme has a gradient, its first colour.</summary>
    public static Dictionary<string, Color> Tokens(ThemeDef t, int transparency = 0)
    {
        Color baseC = C(t.Base), mantle = C(t.Mantle), crust = C(t.Crust), s0 = C(t.Surface0), s1 = C(t.Surface1),
              s2 = C(t.Surface2), text = C(t.Text), sub = C(t.Subtext), accent = C(t.Accent), lav = C(t.Lavender);

        // Translucent mode lets the compositor's blur show through the chrome (sidebar, title bar, content).
        // transparency is 0 (opaque) to 90 %; the sidebar is a little clearer than the file area, which stays more readable.
        transparency = Math.Clamp(transparency, 0, 90);
        double sideClear = transparency == 0 ? 0 : Math.Min(95, transparency * 1.2 + 6) / 100.0;
        byte sideA = (byte)Math.Round(255 * (1 - sideClear));
        byte baseA = (byte)Math.Round(255 * (1 - transparency / 100.0));

        var tokens = new Dictionary<string, Color>
        {
            ["SidebarBg"] = WithA(mantle, sideA),
            ["ContentBg"] = WithA(baseC, baseA),
            ["PanelBg"] = Mix(baseC, s0, 0.55),
            ["MenuBg"] = Mix(baseC, s0, t.IsLight ? 0.25 : 0.6),
            ["HoverBg"] = Mix(baseC, s0, t.IsLight ? 0.6 : 0.75),
            ["SelectedBg"] = Mix(baseC, accent, t.IsLight ? 0.16 : 0.17),
            ["LineBrush"] = s1,
            ["TextBrush"] = text,
            ["MutedBrush"] = sub,
            ["SectionBrush"] = Mix(sub, accent, 0.3),
            ["AccentBrush"] = accent,
            ["AccentSoftBrush"] = WithA(lav, 0x80),
            ["SelBorderBrush"] = WithA(lav, 0xD0),
            ["HoverBorderBrush"] = WithA(accent, 0x50),
            ["InputBg"] = t.IsLight ? C("#FFFFFF") : crust,
            ["TrackBrush"] = s0,
            ["ThumbBrush"] = s1,
            ["ThumbHoverBrush"] = s2,
            ["RootBorder"] = t.IsLight ? s1 : crust,
            ["SplitterBg"] = WithA(t.IsLight ? s0 : crust, sideA),
            ["DropzoneBg"] = Mix(mantle, baseC, 0.5),
            ["FaintBrush"] = s2,
            ["ToastBg"] = t.IsLight ? Mix(baseC, s0, 0.5) : s0,
            ["AccentGradientBrush"] = accent,
        };
        if (t.AccentMid != null && t.AccentEnd != null)
        {
            tokens["SectionBrush"] = accent;
            tokens["SelBorderBrush"] = WithA(accent, 0xD8);
            tokens["HoverBorderBrush"] = WithA(accent, 0x58);
        }
        if (t.Areas != null)
            foreach (var (key, hex) in t.Areas)
                if (tokens.TryGetValue(key, out var derived)) tokens[key] = WithA(C(hex), derived.A);
        return tokens;
    }

    public static void Apply(string name, int transparency)
    {
        var t = Find(name);
        Current = t;
        var tokens = Tokens(t, transparency);
        var app = Application.Current;
        if (app == null) return;
        var res = app.Resources;
        foreach (var (key, color) in tokens)
        {
            if (t.AccentMid != null && t.AccentEnd != null && t.Areas?.ContainsKey(key) != true
                && key is ("AccentGradientBrush" or "SectionBrush" or "SelBorderBrush" or "HoverBorderBrush"))
                res[key] = Gradient(color, WithA(C(t.AccentMid), color.A), WithA(C(t.AccentEnd), color.A));
            else if (!(res.TryGetValue(key, out var old) && old is SolidColorBrush b && b.Color == color)) // only what changed, so dragging a slider stays smooth
                res[key] = new SolidColorBrush(color);
        }
        var accent = tokens["AccentBrush"];
        // Fluent's own controls (sliders, text selection, progress) pick up the theme's accent too
        res["SystemAccentColor"] = accent;
        res["SystemAccentColorLight1"] = Mix(accent, Colors.White, 0.15);
        res["SystemAccentColorLight2"] = Mix(accent, Colors.White, 0.3);
        res["SystemAccentColorLight3"] = Mix(accent, Colors.White, 0.45);
        res["SystemAccentColorDark1"] = Mix(accent, Colors.Black, 0.15);
        res["SystemAccentColorDark2"] = Mix(accent, Colors.Black, 0.3);
        res["SystemAccentColorDark3"] = Mix(accent, Colors.Black, 0.45);
        app.RequestedThemeVariant = t.IsLight ? ThemeVariant.Light : ThemeVariant.Dark;
        Changed?.Invoke();
    }

    public static IBrush Swatch(ThemeDef t) => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(C(t.Base), 0.5), new GradientStop(C(t.Accent), 0.5) }
    };

    public static Color WithA(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    public static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));

    /// <summary>The current value of a theme brush, for code that draws with it.</summary>
    public static IBrush Brush(string key) =>
        Application.Current?.Resources.TryGetResource(key, null, out var v) == true && v is IBrush b ? b : Brushes.Gray;

    static LinearGradientBrush Gradient(Color c1, Color c2, Color c3) => new()
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0.25, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(c1, 0.0),
            new GradientStop(c2, 0.52),
            new GradientStop(c3, 1.0),
        }
    };

    public static Color ColorOf(string key) => Brush(key) switch
    {
        ISolidColorBrush s => s.Color,
        IGradientBrush g when g.GradientStops.Count > 0 => g.GradientStops[0].Color,
        _ => Colors.Gray
    };
}
