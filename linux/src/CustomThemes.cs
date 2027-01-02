using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Orbit;

/// <summary>The user's own themes: reading and changing single colours, saving, sharing as a file.</summary>
public static partial class Themes
{
    /// <summary>The theme that is being edited. While it's set, it stands in for the saved theme of the same name.</summary>
    public static ThemeDef Draft { get; set; }

    /// <summary>Every theme with fixed colours: the built-in ones, then the user's own.</summary>
    public static IEnumerable<ThemeDef> All => BuiltIn.Concat(AppSettings.Current.CustomThemes);

    public static readonly (string Key, string Title)[] BaseColors =
    {
        ("Base", "Main background"), ("Mantle", "Side background"), ("Crust", "Deepest background"),
        ("Surface0", "Surfaces"), ("Surface1", "Lines and borders"), ("Surface2", "Faint details"),
        ("Text", "Text"), ("Subtext", "Secondary text"), ("Accent", "Accent colour"), ("Lavender", "Second accent colour"),
        ("AccentMid", "Accent gradient, middle"), ("AccentEnd", "Accent gradient, end"),
    };

    public static readonly (string Title, (string Key, string Title)[] Items)[] AreaColors =
    {
        ("Areas", new[]
        {
            ("ContentBg", "File area"), ("SidebarBg", "Sidebar and info panel"), ("PanelBg", "Cards and boxes"), ("MenuBg", "Menus"),
            ("InputBg", "Input fields"), ("DropzoneBg", "Dropzone"), ("ToastBg", "Notifications"), ("RootBorder", "Window border"), ("SplitterBg", "Divider next to the sidebar"),
        }),
        ("Text and lines", new[]
        {
            ("TextBrush", "Text"), ("MutedBrush", "Secondary text"), ("SectionBrush", "Headings"), ("FaintBrush", "Hints and placeholders"), ("LineBrush", "Lines and borders"),
        }),
        ("Selection and highlights", new[]
        {
            ("AccentBrush", "Accent colour"), ("AccentGradientBrush", "Active tab and progress"), ("SelectedBg", "Selected item"), ("SelBorderBrush", "Border of the selected item"),
            ("HoverBg", "Under the pointer"), ("HoverBorderBrush", "Border under the pointer"), ("AccentSoftBrush", "Selection frame"),
        }),
        ("Bars", new[] { ("TrackBrush", "Background of bars and sliders"), ("ThumbBrush", "Scroll bar"), ("ThumbHoverBrush", "Scroll bar under the pointer") }),
    };

    static readonly HashSet<string> AreaKeys = AreaColors.SelectMany(g => g.Items).Select(i => i.Key).ToHashSet(StringComparer.Ordinal);

    public static string Get(ThemeDef t, string key) => key switch
    {
        "Base" => t.Base, "Mantle" => t.Mantle, "Crust" => t.Crust, "Surface0" => t.Surface0, "Surface1" => t.Surface1, "Surface2" => t.Surface2,
        "Text" => t.Text, "Subtext" => t.Subtext, "Accent" => t.Accent, "Lavender" => t.Lavender, "AccentMid" => t.AccentMid, "AccentEnd" => t.AccentEnd,
        _ => t.Areas != null && t.Areas.TryGetValue(key, out var hex) ? hex : null,
    };

    /// <summary>A copy with one colour changed. Null takes an area's own colour away, so it follows the basic colours again.</summary>
    public static ThemeDef With(ThemeDef t, string key, string hex)
    {
        switch (key)
        {
            case "Base": return t with { Base = hex, IsLight = WallpaperTheme.Luminance(C(hex)) > 0.5 };
            case "Mantle": return t with { Mantle = hex };
            case "Crust": return t with { Crust = hex };
            case "Surface0": return t with { Surface0 = hex };
            case "Surface1": return t with { Surface1 = hex };
            case "Surface2": return t with { Surface2 = hex };
            case "Text": return t with { Text = hex };
            case "Subtext": return t with { Subtext = hex };
            case "Accent": return t with { Accent = hex };
            case "Lavender": return t with { Lavender = hex };
            case "AccentMid": return t with { AccentMid = hex };
            case "AccentEnd": return t with { AccentEnd = hex };
        }
        var areas = new Dictionary<string, string>(t.Areas ?? new(), StringComparer.Ordinal);
        if (hex == null) areas.Remove(key); else areas[key] = hex;
        return t with { Areas = areas.Count == 0 ? null : areas };
    }

    public static bool IsHex(string s) => s != null && Regex.IsMatch(s, @"\A#[0-9A-Fa-f]{6}\z");

    public static bool IsBuiltIn(string name) =>
        string.Equals(name, WallpaperName, StringComparison.OrdinalIgnoreCase) || BuiltIn.Any(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

    public static ThemeDef FindCustom(string name) =>
        AppSettings.Current.CustomThemes.Find(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>An own theme's Description is the name of the theme it was made from.</summary>
    public static string Describe(ThemeDef t) =>
        FindCustom(t.Name) == null ? t.Description : string.IsNullOrEmpty(t.Description) ? "" : string.Format(Loc.T("Based on {0}"), t.Description);

    /// <summary>A theme from a file as it may be used, or null when colours are missing or wrong.</summary>
    public static ThemeDef Clean(ThemeDef t)
    {
        static string Line(string s, int max)
        {
            s = new string((s ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
            return s.Length > max ? s[..max].Trim() : s;
        }
        if (t == null || Line(t.Name, MaxName).Length == 0) return null;
        if (BaseColors.Any(c => c.Key is not ("AccentMid" or "AccentEnd") && !IsHex(Get(t, c.Key)))) return null;
        bool gradient = IsHex(t.AccentMid) && IsHex(t.AccentEnd);
        var areas = t.Areas?.Where(a => AreaKeys.Contains(a.Key) && IsHex(a.Value)).ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal);
        return t with
        {
            Name = Line(t.Name, MaxName), Description = Line(t.Description, 100), Areas = areas?.Count > 0 ? areas : null,
            AccentMid = gradient ? t.AccentMid : null, AccentEnd = gradient ? t.AccentEnd : null,
        };
    }

    public const int MaxName = 60;

    /// <summary>The name itself, or with a number when there already is a theme called that.</summary>
    public static string FreeName(string name)
    {
        var free = name;
        for (int i = 2; IsBuiltIn(free) || FindCustom(free) != null; i++) free = $"{name} ({i})";
        return free;
    }

    /// <summary>Adds an own theme, or replaces the one with the same name.</summary>
    public static void SaveCustom(ThemeDef t)
    {
        var list = AppSettings.Current.CustomThemes;
        int at = list.FindIndex(x => string.Equals(x.Name, t.Name, StringComparison.OrdinalIgnoreCase));
        if (at >= 0) list[at] = t; else list.Add(t);
    }

    // ---------- sharing ----------
    sealed record ThemeFile(string Format, int Version, ThemeDef Theme);
    const string FileFormat = "Orbit.Theme";
    static readonly JsonSerializerOptions FileJson = new() { WriteIndented = true };

    public static Task ExportAsync(ThemeDef t, Stream stream) => JsonSerializer.SerializeAsync(stream, new ThemeFile(FileFormat, 1, t), FileJson);

    /// <summary>Adds the theme in the file to the user's own, under a free name.</summary>
    public static async Task<ThemeDef> ImportAsync(Stream stream)
    {
        var data = new MemoryStream();
        var buffer = new byte[16 * 1024];
        for (int n; (n = await stream.ReadAsync(buffer)) > 0;)
        {
            data.Write(buffer, 0, n);
            if (data.Length > 256 * 1024) throw new InvalidDataException(Loc.T("This isn't an Orbit theme."));
        }
        ThemeFile file = null;
        try { file = JsonSerializer.Deserialize<ThemeFile>(data.ToArray()); } catch (JsonException) { }
        if (file?.Format != FileFormat || Clean(file.Theme) is not { } t) throw new InvalidDataException(Loc.T("This isn't an Orbit theme."));
        if (file.Version != 1) throw new InvalidDataException(Loc.T("This theme was made with a newer version of Orbit."));
        t = t with { Name = FreeName(t.Name) };
        SaveCustom(t);
        return t;
    }
}
