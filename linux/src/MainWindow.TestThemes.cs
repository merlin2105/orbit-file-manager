using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Orbit;

/// <summary>Test command "themetest DIR": the theme editor, own themes, export and import.</summary>
public partial class MainWindow
{
    async Task RunThemeTest(string dir, Action<string> log)
    {
        void Check(bool ok, string what) => log((ok ? "  PASS " : "  FAIL ") + what);
        string Now(string key) => WallpaperTheme.Hex(Themes.ColorOf(key));
        Directory.CreateDirectory(dir);
        SetTranslucent(false);
        SetTheme("Nord");
        var before = Themes.Tokens(Themes.Find("Nord")).Keys.ToDictionary(k => k, Now);

        log("  -- the theme in use");
        OpenThemeEditor("Nord");
        var editor = themeEditor;
        await Task.Delay(300);
        var keys = Themes.BaseColors.Count(c => Themes.Get(Themes.Find("Nord"), c.Key) != null) + Themes.AreaColors.Sum(g => g.Items.Length);
        var sliders = editor.GetVisualDescendants().OfType<Slider>().ToList();
        Check(sliders.Count == keys && before.Keys.All(k => Themes.AreaColors.Any(g => g.Items.Any(i => i.Key == k))), $"every colour has a slider ({sliders.Count})");
        Check(editor.GetVisualDescendants().OfType<TextBox>().Any(t => t.Text == "#2E3440") && !editor.Dirty && Themes.Draft == null, "the numbers are shown and opening changes nothing");
        var baseSlider = sliders[0];
        double start = baseSlider.Value;
        baseSlider.Value = start + 20;
        await Task.Delay(100);
        var lighter = Now("ContentBg");
        Check(lighter != before["ContentBg"] && WallpaperTheme.Luminance(Themes.C(lighter)) > WallpaperTheme.Luminance(Themes.C(before["ContentBg"])), $"the slider shows at once: {before["ContentBg"]} -> {lighter}");
        Check(Now("PanelBg") != before["PanelBg"] && Now("TextBrush") == before["TextBrush"], "areas made from that colour follow, others don't");
        baseSlider.Value = 100; baseSlider.Value = start;
        await Task.Delay(100);
        Check(Math.Abs(Themes.ColorOf("ContentBg").B - Themes.C("#2E3440").B) <= 2 && Now("ContentBg") != Now("TextBrush"), $"over white and back the hue is still there ({Now("ContentBg")})");
        editor.Set("MenuBg", "#123456");
        await Task.Delay(100);
        Check(Now("MenuBg") == "#123456", "one area alone");
        editor.Set("Base", "#303030");
        await Task.Delay(100);
        Check(Now("MenuBg") == "#123456" && Now("ContentBg") == "#303030", "its own colour stays when a basic colour changes");
        editor.Undo("MenuBg"); editor.Undo("Base");
        await Task.Delay(100);
        Check(!editor.Dirty && before.All(kv => Now(kv.Key) == kv.Value), "undo brings every colour back");
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 60; i++) { baseSlider.Value = 20 + i * 0.5; await Task.Delay(1); }
        Check(sw.ElapsedMilliseconds < 2500, $"60 slider steps in {sw.ElapsedMilliseconds} ms");
        editor.Discard();
        await Task.Delay(300);
        Check(Themes.Draft == null && before.All(kv => Now(kv.Key) == kv.Value), "closing without saving brings every colour back");

        log("  -- saving");
        Check(ThemeEditor.NameProblem("") != null && ThemeEditor.NameProblem("nord") != null && ThemeEditor.NameProblem(Themes.WallpaperName) != null && ThemeEditor.NameProblem("Mein Nord") == null, "a built-in theme can't be overwritten");
        OpenThemeEditor("Nord");
        themeEditor.Set("Accent", "#FF0000"); themeEditor.Set("SidebarBg", "#112233");
        await Task.Delay(100);
        themeEditor.SaveAs("Mein Nord");
        await Task.Delay(300);
        Check(S.Theme == "Mein Nord" && themeEditor == null && Now("AccentBrush") == "#FF0000" && Now("SidebarBg") == "#112233", "saved under its name and in use");
        Check(Themes.Find("Nord").Accent == "#88C0D0" && Themes.BuiltIn.Length == 17 && Themes.Describe(Themes.Find("Mein Nord")).Contains("Nord"), "the original is unchanged");
        var again = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(S));
        again.Normalize();
        Check(again.Theme == "Mein Nord" && again.CustomThemes.Count == 1 && again.CustomThemes[0].Areas["SidebarBg"] == "#112233" && again.CustomThemes[0].Accent == "#FF0000", "it's still there after a restart");

        log("  -- a theme not in use");
        var used = Now("ContentBg");
        OpenThemeEditor("Gruvbox Light");
        themeEditor.Set("Base", "#101010");
        await Task.Delay(100);
        Check(Now("ContentBg") == used && themeEditor.Dirty, "the app keeps its colours");
        themeEditor.SaveAs("Dunkles Gruvbox");
        await Task.Delay(300);
        Check(S.Theme == "Mein Nord" && Now("ContentBg") == used && Themes.FindCustom("Dunkles Gruvbox") is { IsLight: false }, "saved, but not switched to; now it counts as dark");
        OpenThemeEditor("Mein Nord");
        themeEditor.Set("Accent", "#00FF00");
        themeEditor.SaveAs("Mein Nord");
        await Task.Delay(300);
        Check(S.CustomThemes.Count == 2 && Now("AccentBrush") == "#00FF00" && Themes.Describe(Themes.Find("Mein Nord")).EndsWith(" Nord") && !Themes.Describe(Themes.Find("Mein Nord")).Contains("Mein"), "an own theme can be changed again");

        log("  -- an own theme again and again, with settings, colour field and glass open");
        var random = new Random();
        var all = Themes.BaseColors.Where(c => Themes.Get(Themes.Find("Mein Nord"), c.Key) != null).Concat(Themes.AreaColors.SelectMany(g => g.Items)).Select(c => c.Key).ToArray();
        int edits = 0;
        for (int round = 0; round < 12; round++)
        {
            OpenSettings(null);
            SetTranslucent(round % 2 == 1);
            OpenThemeEditor("Mein Nord");
            await Task.Delay(random.Next(150));
            if (round % 3 > 0) themeEditor.OpenPicker(all[random.Next(all.Length)]);
            for (int k = 0; k < 25; k++, edits++)
            {
                themeEditor.Set(all[random.Next(all.Length)], $"#{random.Next(1 << 24):X6}");
                if (random.Next(3) > 0) await Task.Delay(random.Next(30));
            }
            if (round % 4 == 2) await Task.Delay(300); // long enough for the icons to follow
            if (round % 4 == 3) settingsWindow.Close();
            if (round % 5 == 4) themeEditor.Discard(); else themeEditor.SaveAs("Mein Nord");
            await Task.Delay(random.Next(100));
        }
        await Task.Delay(500);
        settingsWindow?.Close();
        SetTranslucent(false);
        Check(themeEditor == null && Themes.Draft == null && S.Theme == "Mein Nord" && Now("TextBrush") == WallpaperTheme.Hex(Themes.Tokens(Themes.Find("Mein Nord"))["TextBrush"]), $"{edits} changes in 12 rounds");
        OpenThemeEditor("Mein Nord");
        themeEditor.Set("Accent", "#00FF00"); themeEditor.Set("SidebarBg", "#112233");
        themeEditor.SaveAs("Mein Nord");
        await Task.Delay(200);

        log("  -- export and import");
        var file = Path.Combine(dir, "mein.orbit-theme.json");
        await using (var o = File.Create(file)) await Themes.ExportAsync(Themes.Find("Mein Nord"), o);
        ThemeDef came;
        await using (var i = File.OpenRead(file)) came = await Themes.ImportAsync(i);
        Check(came.Name == "Mein Nord (2)" && Themes.Tokens(came).All(kv => Themes.Tokens(Themes.Find("Mein Nord"))[kv.Key] == kv.Value), "a name that's taken gets a number, the colours are the same");
        DeleteTheme(Themes.Find("Mein Nord"));
        await Task.Delay(200);
        Check(S.Theme == "Nord" && Now("AccentBrush") == "#88C0D0", "deleting the theme in use goes back to the one it's based on");
        await using (var i = File.OpenRead(file)) came = await Themes.ImportAsync(i);
        Check(came.Name == "Mein Nord" && came.Areas["SidebarBg"] == "#112233", "imported on a computer that doesn't have it");
        int count = S.CustomThemes.Count;
        var good = File.ReadAllText(file);
        foreach (var (bad, what) in new[] { ("{}", "another JSON file"), ("nonsense", "no JSON"), (good.Replace("#00FF00", "red; x"), "a wrong colour"), (good.Replace("\"Version\": 1", "\"Version\": 2"), "a newer version"), (new string('x', 300_000), "a huge file"), ("{\"Format\":\"Orbit.Theme\",\"Version\":1}", "no theme inside") })
        {
            string error = null;
            try { await Themes.ImportAsync(new MemoryStream(Encoding.UTF8.GetBytes(bad))); } catch (InvalidDataException ex) { error = ex.Message; }
            Check(error != null && S.CustomThemes.Count == count, $"refused: {what} ({error})");
        }
        log("  themetest done");
    }
}
