using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Orbit;

/// <summary>Settings: Appearance, Icons, General, Network, Shortcuts, About. Every change applies at once.</summary>
public sealed class SettingsWindow : OrbitWindow
{
    async System.Threading.Tasks.Task TransferSettingsAsync(bool importing)
    {
        var title = Loc.T(importing ? "Import settings" : "Export settings");
        var type = new FilePickerFileType("JSON") { Patterns = new[] { "*.json" } };
        try
        {
            if (importing)
            {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                { Title = title, FileTypeFilter = new[] { type } });
                if (files.Count == 0) return;
                await using var stream = await files[0].OpenReadAsync();
                var settings = await AppSettings.ReadBackupAsync(stream);
                if (!await Dialog.Ask(this, title,
                    Loc.T("Replace all Orbit settings on next restart? Orbit keeps a copy of the previous settings."),
                    title, Loc.T("Cancel"), warning: true, yesIsDefault: false)) return;
                AppSettings.StageRestore(settings);
                await Dialog.Info(this, title, Loc.T("Restart Orbit to apply the imported settings."));
                return;
            }

            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            { Title = title, SuggestedFileName = "orbit-settings.json", DefaultExtension = "json", FileTypeChoices = new[] { type } });
            if (file == null) return;
            await using (var stream = await file.OpenWriteAsync())
            {
                if (stream.CanSeek) stream.SetLength(0);
                await AppSettings.ExportAsync(stream);
            }
            await Dialog.Info(this, title, Loc.T("Settings exported."));
        }
        catch (Exception ex)
        {
            await Dialog.Info(this, title, ex.Message, warning: true);
        }
    }

    readonly MainWindow main;
    static AppSettings S => AppSettings.Current;

    readonly RadioButton navAppearance, navIcons, navView, navSidebar, navGeneral, navNetwork, navShortcuts, navAbout;
    readonly StackPanel pageAppearance = new(), pageIcons = new(), pageView = new(), pageSidebar = new(), pageGeneral = new(), pageNetwork = new(), pageShortcuts = new(), pageAbout = new();
    readonly ScrollViewer pageScroll;
    CardGrid themeCards, iconCards;
    CheckBox translucentCheck, thumbCheck, modelThumbCheck;
    Slider transparencySlider;
    TextBlock transparencyText, keyNote, updateTitle, updateText;
    Border transparencyRow;
    StackPanel knownHostsPanel, shortcutRows, sidebarRows;
    Button updateBtn;
    string updateDownloadUrl;
    bool ready;

    public SettingsWindow(MainWindow owner, string page = null)
    {
        main = owner;
        Title = Loc.T("Settings");
        // the remembered size may come from a larger screen
        var screen = owner.Screens.ScreenFromWindow(owner);
        var room = screen == null ? new Size(double.PositiveInfinity, double.PositiveInfinity) : screen.WorkingArea.Size.ToSize(screen.Scaling);
        Float(Math.Min(S.SettingsWidth, room.Width - 64), Math.Min(S.SettingsHeight, room.Height - 64), 700, 440);
        Closing += (_, _) =>
        {
            if (WindowState != WindowState.Normal || CardSize.Width < 1) return;
            (S.SettingsWidth, S.SettingsHeight) = (Math.Round(CardSize.Width), Math.Round(CardSize.Height));
            main.SaveSettingsSoon();
        };

        var root = new Grid { ColumnDefinitions = new ColumnDefinitions("200,*") };
        // ---------- navigation ----------
        var navBorder = new Border { BorderThickness = new Thickness(0, 0, 1, 0) }.Brush(Border.BackgroundProperty, "SidebarBg").Brush(Border.BorderBrushProperty, "LineBrush");
        var nav = new StackPanel { Margin = new Thickness(10, 0, 10, 10) };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Height = 48, Margin = new Thickness(6, 0, 0, 6) };
        head.Children.Add(Ui.Glyph("", 16, "AccentBrush", new Thickness(0, 0, 10, 0)));
        head.Children.Add(new TextBlock { Text = Loc.T("Settings"), FontSize = 15, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        DragArea(head);
        nav.Children.Add(head);
        RadioButton Nav(string glyph, string text)
        {
            var r = new RadioButton { Classes = { "nav" }, Tag = glyph, Content = text, GroupName = "nav" };
            r.IsCheckedChanged += (_, _) => { if (r.IsChecked == true) ShowPage(r); };
            nav.Children.Add(r);
            return r;
        }
        navAppearance = Nav("", Loc.T("Appearance"));
        navIcons = Nav("", Loc.T("Icons"));
        navView = Nav("\ue8a9", Loc.T("View"));
        navSidebar = Nav("\ue89f", Loc.T("Sidebar"));
        navGeneral = Nav("", Loc.T("General"));
        navNetwork = Nav("", Loc.T("Network"));
        navShortcuts = Nav("", Loc.T("Shortcuts"));
        navAbout = Nav("", Loc.T("About"));
        navBorder.Child = nav;
        root.Children.Add(navBorder);

        // ---------- pages ----------
        var right = new Grid();
        Grid.SetColumn(right, 1);
        var topBar = new Border { Height = 48, VerticalAlignment = VerticalAlignment.Top, Background = Brushes.Transparent };
        DragArea(topBar);
        right.Children.Add(topBar);
        var close = Ui.Icon("", 11);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.VerticalAlignment = VerticalAlignment.Top;
        close.Margin = new Thickness(0, 8, 8, 0);
        close.Click += (_, _) => Close();
        close.ZIndex = 2;
        right.Children.Add(close);
        var pages = new Grid { Margin = new Thickness(28, 0, 28, 24), MaxWidth = 1200 };
        foreach (var p in new[] { pageAppearance, pageIcons, pageView, pageSidebar, pageGeneral, pageNetwork, pageShortcuts, pageAbout }) pages.Children.Add(p);
        pageScroll = new ScrollViewer { Margin = new Thickness(0, 48, 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = pages };
        right.Children.Add(pageScroll);
        root.Children.Add(right);
        SetBody(root);

        BuildAppearance();
        BuildIcons();
        BuildView();
        BuildSidebar();
        BuildGeneral();
        BuildNetwork();
        BuildShortcuts();
        BuildAbout();

        switch (page)
        {
            case "view": navView.IsChecked = true; break;
            case "sidebar": navSidebar.IsChecked = true; break;
            case "general": navGeneral.IsChecked = true; break;
            case "network": navNetwork.IsChecked = true; break;
            case "shortcuts": navShortcuts.IsChecked = true; break;
            case "icons": navIcons.IsChecked = true; break;
            case "about": navAbout.IsChecked = true; break;
            default: navAppearance.IsChecked = true; break;
        }
        Themes.Changed += OnThemeChanged;
        Closed += (_, _) => { Themes.Changed -= OnThemeChanged; cardsTimer?.Stop(); };
        AddHandler(KeyDownEvent, Settings_PreviewKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        ready = true;
    }

    DispatcherTimer cardsTimer;

    void OnThemeChanged()
    {
        if (Themes.Draft == null) { Dispatcher.UIThread.Post(BuildThemeCards); return; }
        // the theme editor changes colours many times a second
        cardsTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) => { cardsTimer.Stop(); BuildThemeCards(); });
        cardsTimer.Stop();
        cardsTimer.Start();
    }

    /// <summary>Shows the page of the nav item that was just checked. (The previous item is still checked at this
    /// moment — the radio group unchecks it afterwards — so pages are chosen from the new item, not from every item's state.)</summary>
    void ShowPage(RadioButton selected)
    {
        pageAppearance.IsVisible = ReferenceEquals(selected, navAppearance);
        pageIcons.IsVisible = ReferenceEquals(selected, navIcons);
        pageView.IsVisible = ReferenceEquals(selected, navView);
        pageSidebar.IsVisible = ReferenceEquals(selected, navSidebar);
        pageGeneral.IsVisible = ReferenceEquals(selected, navGeneral);
        pageNetwork.IsVisible = ReferenceEquals(selected, navNetwork);
        pageShortcuts.IsVisible = ReferenceEquals(selected, navShortcuts);
        pageAbout.IsVisible = ReferenceEquals(selected, navAbout);
        foreach (var n in new[] { navAppearance, navIcons, navView, navSidebar, navGeneral, navNetwork, navShortcuts, navAbout })
            if (n != null && !ReferenceEquals(n, selected)) n.IsChecked = false;
        if (ReferenceEquals(selected, navNetwork)) BuildKnownHosts();
        if (pageScroll != null) pageScroll.Offset = new Vector(0, 0);
    }

    // =====================================================================
    // Appearance
    // =====================================================================
    void BuildAppearance()
    {
        var p = pageAppearance;
        p.Children.Add(Ui.H1(Loc.T("Appearance")));
        p.Children.Add(Ui.Sub(Loc.T("Changes apply instantly and are remembered.")));
        p.Children.Add(Ui.H2(Loc.T("Theme")));
        themeCards = new CardGrid { MinItemWidth = 160 };
        p.Children.Add(themeCards);
        BuildThemeCards();
        p.Children.Add(Ui.H2(Loc.T("Window")));
        translucentCheck = Ui.Check(null, S.Translucent);
        translucentCheck.Click += (_, _) =>
        {
            main.SetTranslucent(translucentCheck.IsChecked == true);
            transparencyRow.Opacity = S.Translucent ? 1 : 0.6;
        };
        p.Children.Add(Ui.SettingRow(Loc.T("Translucent window (blur)"), "Lets your desktop show through, blurred, where the compositor supports it (KDE Plasma, Hyprland, picom…).", translucentCheck));

        var tr = new StackPanel();
        var top = new DockPanel();
        transparencyText = new TextBlock { Text = $"{S.Transparency}%", FontWeight = FontWeight.SemiBold }.Brush(TextBlock.ForegroundProperty, "AccentBrush");
        DockPanel.SetDock(transparencyText, Dock.Right);
        top.Children.Add(transparencyText);
        top.Children.Add(new TextBlock { Text = Loc.T("Transparency") });
        tr.Children.Add(top);
        transparencySlider = new Slider { Minimum = 5, Maximum = 90, Value = S.Transparency, SmallChange = 1, LargeChange = 5, TickFrequency = 1, IsSnapToTickEnabled = true, Margin = new Thickness(0, 6, 0, 0) };
        transparencySlider.PropertyChanged += (_, e) =>
        {
            if (e.Property != RangeBase.ValueProperty || !ready) return;
            int pct = (int)Math.Round(transparencySlider.Value);
            transparencyText.Text = $"{pct}%";
            main.SetTransparency(pct); // moving the slider turns the glass on
            translucentCheck.IsChecked = true;
            transparencyRow.Opacity = 1;
        };
        tr.Children.Add(transparencySlider);
        var ends = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
        var glass = Ui.Sub(Loc.T("Glass"));
        DockPanel.SetDock(glass, Dock.Right);
        ends.Children.Add(glass);
        ends.Children.Add(Ui.Sub(Loc.T("Subtle")));
        tr.Children.Add(ends);
        tr.Children.Add(Ui.Sub(Loc.T("How much of your desktop shows through. The sidebar is a little clearer than the file list so names stay easy to read."), new Thickness(0, 6, 0, 0)));
        transparencyRow = Ui.Row(tr);
        transparencyRow.Opacity = S.Translucent ? 1 : 0.6;
        p.Children.Add(transparencyRow);

    }

    /// <summary>A labelled slider with a live value and a callback, used for the sidebar metrics.</summary>
    Control SliderSetting(string title, double min, double max, double step, double value, string unit, Action<double> apply)
    {
        string Format(double v) => (step < 1 ? v.ToString("0.0") : Math.Round(v).ToString("0")) + unit;
        var st = new StackPanel();
        var top = new DockPanel();
        var val = new TextBlock { Text = Format(value), FontWeight = FontWeight.SemiBold }.Brush(TextBlock.ForegroundProperty, "AccentBrush");
        DockPanel.SetDock(val, Dock.Right);
        top.Children.Add(val);
        top.Children.Add(new TextBlock { Text = title });
        st.Children.Add(top);
        var slider = new Slider { Minimum = min, Maximum = max, Value = value, SmallChange = step, LargeChange = step * 2, TickFrequency = step, IsSnapToTickEnabled = true, Margin = new Thickness(0, 6, 0, 0) };
        slider.PropertyChanged += (_, e) =>
        {
            if (e.Property != RangeBase.ValueProperty || !ready) return;
            val.Text = Format(slider.Value);
            apply(slider.Value);
        };
        st.Children.Add(slider);
        return Ui.Row(st);
    }

    void BuildThemeCards()
    {
        themeCards.Children.Clear();
        var entries = new System.Collections.Generic.List<object>();
        foreach (var (title, items) in Themes.Groups) { entries.Add(title); entries.AddRange(items); }
        entries.Add("Dynamic");
        entries.Add(WallpaperTheme.Build());
        entries.Add(OwnThemesHead());
        entries.AddRange(S.CustomThemes);
        foreach (var entry in entries)
        {
            if (entry is Control row) { themeCards.Children.Add(row); continue; }
            if (entry is string heading)
            {
                var h = new TextBlock { Text = heading, FontSize = 12.5, FontWeight = FontWeight.SemiBold, Margin = new Thickness(2, themeCards.Children.Count == 0 ? 0 : 6, 0, 8), Classes = { "wide" } }.Brush(TextBlock.ForegroundProperty, "SectionBrush");
                themeCards.Children.Add(h);
                continue;
            }
            var t = (ThemeDef)entry;
            bool selected = Themes.Current.Name == t.Name;
            var stack = new StackPanel();
            stack.Children.Add(new Border { CornerRadius = new CornerRadius(7), ClipToBounds = true, Margin = new Thickness(0, 0, 0, 8), Child = new Panel { Children = { new Viewbox { Stretch = Stretch.Uniform, Child = ThemeEditor.Preview(t) }, ThemeButtons(t) } } });
            var nameRow = new DockPanel();
            if (selected)
            {
                var tick = Ui.Glyph("", 12, "AccentBrush");
                DockPanel.SetDock(tick, Dock.Right);
                nameRow.Children.Add(tick);
            }
            nameRow.Children.Add(new TextBlock { Text = t.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            stack.Children.Add(nameRow);
            stack.Children.Add(Ui.Sub(Themes.Describe(t)));

            var card = new Border
            {
                Padding = new Thickness(8), CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(selected ? 2 : 1), Cursor = new Cursor(StandardCursorType.Hand), Child = stack, Tag = t.Name
            };
            ToolTip.SetTip(card, t.Name == Themes.WallpaperName ? "Follows your desktop: " + WallpaperTheme.Source + "\nUpdates by itself when pywal or your desktop's accent colour changes." : selected ? Loc.T("Current theme") : "Use " + t.Name);
            card.Brush(Border.BackgroundProperty, "PanelBg").Brush(Border.BorderBrushProperty, selected ? "AccentBrush" : "LineBrush");
            card.PointerReleased += (s, e) => { if (e.InitialPressMouseButton == MouseButton.Left) main.SetTheme((string)((Control)s!).Tag); };
            themeCards.Children.Add(card);
        }
    }

    /// <summary>The pencil on every theme; own themes can also be exported and deleted.</summary>
    Control ThemeButtons(ThemeDef t)
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        void Add(string glyph, string tip, Action click)
        {
            var b = Ui.Icon(glyph, 12, Loc.T(tip));
            (b.Width, b.Height, b.Padding) = (26, 24, new Thickness(0));
            Avalonia.Automation.AutomationProperties.SetName(b, Loc.T(tip) + ": " + t.Name);
            b.Click += (_, _) => click();
            bar.Children.Add(b);
        }
        Add("\ue70f", "Edit theme", () => main.OpenThemeEditor(t.Name));
        if (Themes.FindCustom(t.Name) != null)
        {
            Add("\ue72d", "Export theme", () => _ = ExportTheme(t));
            Add("\ue74d", "Delete theme", () => _ = DeleteTheme(t));
        }
        return new Border { Child = bar, CornerRadius = new CornerRadius(6), Margin = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top }.Brush(Border.BackgroundProperty, "PanelBg");
    }

    Control OwnThemesHead()
    {
        var import = Ui.Dlg(Loc.T("Import theme…"));
        import.Click += (_, _) => _ = ImportThemes();
        import.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(import, Dock.Right);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = Loc.T("Own themes"), FontSize = 12.5, FontWeight = FontWeight.SemiBold }.Brush(TextBlock.ForegroundProperty, "SectionBrush"));
        if (S.CustomThemes.Count == 0) text.Children.Add(Ui.Sub(Loc.T("Click the pencil on a theme to make your own version of it."), new Thickness(0, 2, 10, 0)));
        return new DockPanel { Classes = { "wide" }, Margin = new Thickness(2, 6, 0, 10), Children = { import, text } };
    }

    static readonly FilePickerFileType ThemeFiles = new("Orbit theme") { Patterns = new[] { "*.json" } };

    async System.Threading.Tasks.Task ExportTheme(ThemeDef t)
    {
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            { Title = Loc.T("Export theme"), SuggestedFileName = t.Name.Replace('/', '-').TrimStart('.') + ".orbit-theme.json", DefaultExtension = "json", FileTypeChoices = new[] { ThemeFiles } });
            if (file == null) return;
            await using var stream = await file.OpenWriteAsync();
            if (stream.CanSeek) stream.SetLength(0);
            await Themes.ExportAsync(t, stream);
        }
        catch (Exception ex) { await Dialog.Info(this, Loc.T("Export theme"), ex.Message, warning: true); }
    }

    async System.Threading.Tasks.Task ImportThemes()
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = Loc.T("Import theme"), AllowMultiple = true, FileTypeFilter = new[] { ThemeFiles } });
            foreach (var file in files)
            {
                try
                {
                    await using var stream = await file.OpenReadAsync();
                    await Themes.ImportAsync(stream);
                }
                catch (Exception ex) { await Dialog.Info(this, Loc.T("Import theme"), file.Name + "\n\n" + ex.Message, warning: true); }
            }
        }
        catch (Exception ex) { await Dialog.Info(this, Loc.T("Import theme"), ex.Message, warning: true); }
        main.SaveSettingsSoon();
        BuildThemeCards();
    }

    async System.Threading.Tasks.Task DeleteTheme(ThemeDef t)
    {
        if (!await Dialog.Ask(this, Loc.T("Delete theme"), string.Format(Loc.T("Delete your theme “{0}”? This can't be undone."), t.Name), Loc.T("Delete"), Loc.T("Cancel"), warning: true, yesIsDefault: false)) return;
        main.DeleteTheme(t);
        BuildThemeCards();
    }

    // =====================================================================
    // Icons
    // =====================================================================
    void BuildIcons()
    {
        var p = pageIcons;
        p.Children.Add(Ui.H1(Loc.T("Icons")));
        p.Children.Add(Ui.Sub(Loc.T("Choose how files and folders look. Packs can also come from any freedesktop icon theme folder.")));
        p.Children.Add(Ui.H2(Loc.T("Icon pack")));
        iconCards = new CardGrid { MinItemWidth = 230 };
        p.Children.Add(iconCards);
        BuildIconCards();
        p.Children.Add(Ui.H2(Loc.T("Previews")));
        thumbCheck = Ui.Check(null, S.PackThumbnails);
        thumbCheck.Click += (_, _) => main.SetPackThumbnails(thumbCheck.IsChecked == true);
        p.Children.Add(Ui.SettingRow(Loc.T("Keep photo and video thumbnails"), "With an icon pack on, pictures and videos still show a preview in Grid view.", thumbCheck));
        modelThumbCheck = Ui.Check(null, S.ModelThumbnails);
        modelThumbCheck.Click += (_, _) => main.SetModelThumbnails(modelThumbCheck.IsChecked == true);
        p.Children.Add(Ui.SettingRow(Loc.T("3D model thumbnails"), "STL, OBJ, 3MF, glTF and similar files show their preview in Grid view. Turn this off to keep the plain icon.", modelThumbCheck));
    }

    void BuildIconCards()
    {
        iconCards.Children.Clear();
        var samples = new[] { "folder-base", "folder-images", "folder-download", "javascript", "python", "pdf", "zip" };
        foreach (var pack in IconPack.All)
        {
            var id = pack.Id;
            bool selected = S.IconPack == id;
            bool customUnset = id == IconPack.Custom && string.IsNullOrEmpty(S.CustomIconTheme);
            string problem = id == IconPack.System || customUnset ? null : IconPack.ErrorFor(id);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 10), Height = 30, ClipToBounds = true };
            if (id == IconPack.System)
            {
                foreach (var names in new[] { new[] { "folder" }, new[] { "folder-pictures", "folder" }, new[] { "folder-download", "folder" },
                                              Mime.IconNames("application/javascript").ToArray(), Mime.IconNames("text/x-python").ToArray(),
                                              Mime.IconNames("application/pdf").ToArray(), Mime.IconNames("application/zip").ToArray() })
                {
                    var img = IconService.Themed(names, 48);
                    if (img != null) row.Children.Add(new Image { Source = img, Width = 24, Height = 24, Margin = new Thickness(0, 0, 5, 0) });
                }
            }
            else if (!customUnset && problem == null)
            {
                foreach (var icon in samples)
                {
                    var src = IconPack.RenderFrom(id, icon, 48) ?? IconPack.RenderFrom(id, icon.StartsWith("folder") ? "folder-base" : "document", 48);
                    row.Children.Add(new Image { Source = src, Width = 24, Height = 24, Margin = new Thickness(0, 0, 5, 0) });
                }
            }
            else
            {
                row.Children.Add(new TextBlock { Text = "", Classes = { "icon" }, FontSize = 20, Margin = new Thickness(0, 0, 8, 0), Foreground = new SolidColorBrush(Color.FromRgb(0xF9, 0xD8, 0x6B)) });
            }
            var stack = new StackPanel();
            stack.Children.Add(row);
            var nameRow = new DockPanel();
            if (selected)
            {
                var tick = Ui.Glyph("", 12, "AccentBrush");
                DockPanel.SetDock(tick, Dock.Right);
                nameRow.Children.Add(tick);
            }
            var title = id == IconPack.Custom && !customUnset ? "Freedesktop: " + System.IO.Path.GetFileName(S.CustomIconTheme.TrimEnd('/'))
                      : id == IconPack.System ? $"System ({SystemIcons.ThemeName ?? SystemIcons.ConfiguredTheme()})" : pack.Name;
            nameRow.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            stack.Children.Add(nameRow);
            var text = problem != null ? (id == IconPack.Custom ? problem : "Not installed — its icon file is missing from the icons folder.")
                     : id == IconPack.Custom && !customUnset ? "Click to choose a different theme folder" : Loc.T(pack.Description);
            stack.Children.Add(Ui.Sub(text));

            var card = new Border
            {
                Padding = new Thickness(12), CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(selected ? 2 : 1), Cursor = new Cursor(StandardCursorType.Hand), Child = stack, Tag = id,
                Opacity = problem != null && id != IconPack.Custom ? 0.55 : 1
            };
            card.Brush(Border.BackgroundProperty, "PanelBg").Brush(Border.BorderBrushProperty, selected ? "AccentBrush" : "LineBrush");
            card.PointerReleased += async (s, e) =>
            {
                if (e.InitialPressMouseButton != MouseButton.Left) return;
                var tag = (string)((Control)s!).Tag;
                if (tag == IconPack.Custom) await ChooseIconTheme();
                else if (tag == IconPack.System || IconPack.ErrorFor(tag) == null) main.SetIconPack(tag);
                BuildIconCards();
            };
            iconCards.Children.Add(card);
        }
    }

    async System.Threading.Tasks.Task ChooseIconTheme()
    {
        var start = string.IsNullOrEmpty(S.CustomIconTheme) ? System.IO.Path.Combine(Xdg.Data, "icons") : S.CustomIconTheme;
        var opts = new FolderPickerOpenOptions { Title = Loc.T("Choose an icon theme folder (the one with index.theme)"), AllowMultiple = false };
        try { if (Directory.Exists(start)) opts.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(start); } catch { }
        var r = await StorageProvider.OpenFolderPickerAsync(opts);
        var dir = r.Count > 0 ? r[0].TryGetLocalPath() : null;
        if (dir == null) return;
        Cursor = new Cursor(StandardCursorType.Wait);
        var err = main.SetCustomIconTheme(dir);
        Cursor = null;
        if (err != null) await Dialog.Info(this, Loc.T("Icon theme"), err);
    }

    // =====================================================================
    // View: what the file list shows, and in which order
    // =====================================================================
    void BuildView()
    {
        var p = pageView;
        p.Children.Add(Ui.H1(Loc.T("View")));
        p.Children.Add(Ui.H2(Loc.T("Layout")));
        var vg = Ui.Seg(Loc.T("Grid"), "view", S.ViewMode == "grid", "grid");
        var vd = Ui.Seg(Loc.T("Details"), "view", S.ViewMode == "details", "details");
        var vc = Ui.Seg(Loc.T("Columns"), "view", S.ViewMode == "columns", "columns");
        var vt = Ui.Seg(Loc.T("Tree"), "view", S.ViewMode == "tree", "tree");
        foreach (var r in new[] { vg, vd, vc, vt }) r.Click += (s, _) => main.SetViewMode((string)((Control)s!).Tag);
        p.Children.Add(Ui.SettingRow(Loc.T("Show files as"), null, SegIn(vg, vd, vc, vt)));
        p.Children.Add(Ui.H2(Loc.T("Sorting")));
        var sn = Ui.Seg(Loc.T("Name"), "sort", S.SortBy == "name", "name");
        var sd = Ui.Seg(Loc.T("Date"), "sort", S.SortBy == "date", "date");
        var ss = Ui.Seg(Loc.T("Size"), "sort", S.SortBy == "size", "size");
        var st = Ui.Seg(Loc.T("Type"), "sort", S.SortBy == "type", "type");
        foreach (var r in new[] { sn, sd, ss, st }) r.Click += (s, _) => main.SetSort((string)((Control)s!).Tag, S.SortDesc);
        p.Children.Add(Ui.SettingRow(Loc.T("Sort by"), null, SegIn(sn, sd, ss, st)));
        var desc = Ui.Check(null, S.SortDesc);
        desc.Click += (_, _) => main.SetSort(S.SortBy, desc.IsChecked == true);
        p.Children.Add(Ui.SettingRow(Loc.T("Sort descending"), null, desc));
        var foldersFirst = Ui.Check(null, S.FoldersFirst);
        foldersFirst.Click += (_, _) => main.SetFoldersFirst(foldersFirst.IsChecked == true);
        p.Children.Add(Ui.SettingRow(Loc.T("Folders first"), Loc.T("Folders stay above files, whatever the sort direction."), foldersFirst));
        var hiddenLast = Ui.Check(null, S.HiddenLast);
        hiddenLast.Click += (_, _) => main.SetHiddenLast(hiddenLast.IsChecked == true);
        p.Children.Add(Ui.SettingRow(Loc.T("Hidden items last"), Loc.T("Hidden files and folders come after everything else."), hiddenLast));

        p.Children.Add(Ui.H2(Loc.T("What is shown")));
        var hidden = Ui.Check(null, S.ShowHidden);
        hidden.Click += (_, _) => main.SetShowHidden(hidden.IsChecked == true);
        p.Children.Add(Ui.SettingRow(Loc.T("Show hidden items"), Loc.T("Shortcut: Ctrl+H"), hidden));
        var sumFolders = Ui.Check(null, S.SumFolderSizes);
        sumFolders.Click += (_, _) => main.SetSumFolderSizes(sumFolders.IsChecked == true);
        p.Children.Add(Ui.SettingRow(Loc.T("Include folder sizes in the selection total"), Loc.T("Adds the recursive size of selected folders to the “N selected · size” total — slow on big folders (pCloud, network)."), sumFolders));
        p.Children.Add(Ui.H2(Loc.T("Recently added")));
        var recentCheck = Ui.Check(null, S.ShowRecentAdded);
        Control recentWindowRow = null, recentSubRow = null;
        recentCheck.Click += (_, _) =>
        {
            bool on = recentCheck.IsChecked == true;
            if (recentWindowRow != null) recentWindowRow.Opacity = on ? 1 : 0.6;
            if (recentSubRow != null) recentSubRow.Opacity = on ? 1 : 0.6;
            main.SetRecentAdded(on, S.RecentAddedMinutes);
        };
        p.Children.Add(Ui.SettingRow(Loc.T("Recently added first"), Loc.T("Show newly added files and folders at the top, above Folders, for a limited time. Hidden when empty."), recentCheck));

        var rw = new StackPanel();
        var rwTop = new DockPanel();
        var rwText = new TextBlock { Text = $"{S.RecentAddedMinutes} {Loc.T("min")}", FontWeight = FontWeight.SemiBold }.Brush(TextBlock.ForegroundProperty, "AccentBrush");
        DockPanel.SetDock(rwText, Dock.Right);
        rwTop.Children.Add(rwText);
        rwTop.Children.Add(new TextBlock { Text = Loc.T("Time window") });
        rw.Children.Add(rwTop);
        var rwSlider = new Slider { Minimum = 1, Maximum = 120, Value = Math.Clamp(S.RecentAddedMinutes, 1, 120), SmallChange = 1, LargeChange = 5, TickFrequency = 1, IsSnapToTickEnabled = true, Margin = new Thickness(0, 6, 0, 0) };
        rwSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property != RangeBase.ValueProperty || !ready) return;
            int mins = (int)Math.Round(rwSlider.Value);
            rwText.Text = $"{mins} {Loc.T("min")}";
            recentCheck.IsChecked = true;
            if (recentWindowRow != null) recentWindowRow.Opacity = 1;
            if (recentSubRow != null) recentSubRow.Opacity = 1;
            main.SetRecentAdded(true, mins);
        };
        rw.Children.Add(rwSlider);
        rw.Children.Add(Ui.Sub(Loc.T("Items leave this section automatically once they reach this age."), new Thickness(0, 6, 0, 0)));
        recentWindowRow = Ui.Row(rw);
        recentWindowRow.Opacity = S.ShowRecentAdded ? 1 : 0.6;
        p.Children.Add(recentWindowRow);

        var recentSub = Ui.Check(null, S.RecentAddedSubfolders);
        recentSub.Click += (_, _) => main.SetRecentAddedSubfolders(recentSub.IsChecked == true);
        recentSubRow = Ui.SettingRow(Loc.T("Include subfolders"), Loc.T("Also shows new files and folders from all subfolders at the top, with the name of the folder they are in. Hidden folders, network shares and cloud drives are left out."), recentSub);
        recentSubRow.Opacity = S.ShowRecentAdded ? 1 : 0.6;
        p.Children.Add(recentSubRow);

        p.Children.Add(Ui.H2(Loc.T("Git")));
        var gitCheck = Ui.Check(null, S.ShowGitStatus);
        gitCheck.Click += (_, _) => main.SetShowGitStatus(gitCheck.IsChecked == true);
        p.Children.Add(Ui.SettingRow(
            Loc.T("Show Git status"),
            Loc.T("Shows the current branch and coloured status dots on files and folders inside Git repositories. Works locally — no GitHub login needed."),
            gitCheck, GitInfoButton()));
    }

    // =====================================================================
    // Sidebar
    // =====================================================================
    void BuildSidebar()
    {
        var p = pageSidebar;
        p.Children.Add(Ui.H1(Loc.T("Sidebar")));
        p.Children.Add(Ui.H2(Loc.T("Sections")));
        p.Children.Add(Ui.Sub(Loc.T("Choose which sections appear in the sidebar. Places is always shown."), new Thickness(0, -4, 0, 10)));
        sidebarRows = new StackPanel();
        foreach (var (id, label) in MainWindow.SidebarSections)
        {
            var check = Ui.Check(null, main.IsSectionVisible(id));
            var sectionId = id;
            check.Click += (_, _) => main.SetSectionVisible(sectionId, check.IsChecked == true);
            var dock = new DockPanel();
            DockPanel.SetDock(check, Dock.Right);
            dock.Children.Add(check);
            dock.Children.Add(new TextBlock { Text = Loc.T(label), VerticalAlignment = VerticalAlignment.Center });
            sidebarRows.Children.Add(Ui.Row(dock, new Thickness(14, 9), new Thickness(0, 0, 0, 6)));
        }
        p.Children.Add(sidebarRows);

        p.Children.Add(Ui.H2(Loc.T("Your own sections")));
        p.Children.Add(Ui.Sub(Loc.T("Your own sections: drag folders from the file list onto a section in the sidebar to pin them there."), new Thickness(0, -4, 0, 8)));
        customSectionsPanel = new StackPanel();
        p.Children.Add(customSectionsPanel);
        BuildCustomSectionRows();
        var addSectionBtn = Ui.Dlg(Loc.T("New section"));
        addSectionBtn.Click += (_, _) => { main.AddCustomSection(); BuildCustomSectionRows(); };
        p.Children.Add(addSectionBtn);

        p.Children.Add(Ui.H2(Loc.T("Size")));
        p.Children.Add(SliderSetting(Loc.T("Font size"), 9, 22, 0.5, S.SidebarFontSize, " px", v => main.SetSidebarFontSize(v)));
        p.Children.Add(SliderSetting(Loc.T("Row height"), 22, 64, 1, S.SidebarRowHeight, " px", v => main.SetSidebarRowHeight(v)));
        p.Children.Add(Ui.Sub(Loc.T("Text size and row height of the places, bookmarks and drives in the sidebar. The shipped look is 13.5 px text in 34 px rows.")));
    }

    // =====================================================================
    // General
    // =====================================================================
    void BuildGeneral()
    {
        var p = pageGeneral;
        p.Children.Add(Ui.H1(Loc.T("General")));
        p.Children.Add(Ui.H2(Loc.T("Language")));
        var langEn = Ui.Seg("English", "lang", (S.Language ?? "en") == "en", "en");
        var langDe = Ui.Seg("Deutsch", "lang", S.Language == "de", "de");
        foreach (var r in new[] { langEn, langDe }) r.Click += (s, _) => main.SetLanguage((string)((Control)s!).Tag);
        p.Children.Add(Ui.SettingRow(Loc.T("Language"), Loc.T("Orbit restarts to apply the new language."), SegIn(langEn, langDe)));
        p.Children.Add(Ui.H2(Loc.T("Startup")));
        var restore = Ui.Check(null, S.RestoreTabs);
        restore.Click += (_, _) => { S.RestoreTabs = restore.IsChecked == true; main.SaveSettingsSoon(); };
        p.Children.Add(Ui.SettingRow(Loc.T("Reopen my tabs at startup"), Loc.T("Otherwise Orbit starts in your Home folder."), restore));

        p.Children.Add(Ui.H2(Loc.T("System")));
        var defFm = Ui.Check(null, SystemIntegration.IsDefault());
        defFm.Click += async (_, _) =>
        {
            bool want = defFm.IsChecked == true;
            defFm.IsEnabled = false;
            var res = await System.Threading.Tasks.Task.Run(() => main.SetDefaultFileManager(want));
            bool now = SystemIntegration.IsDefault();
            defFm.IsChecked = now;
            defFm.IsEnabled = true;
            main.Toast(!res.ok
                ? Loc.T("Couldn't change the default file manager") + (string.IsNullOrEmpty(res.error) ? "" : ": " + res.error)
                : Loc.T(now ? "Orbit is now the default file manager" : "Dolphin is the default file manager again"));
        };
        p.Children.Add(Ui.SettingRow(Loc.T("Orbit as the default file manager"),
            Loc.T("Makes Orbit the app for folders, the open/save dialogs of browsers and other apps (xdg-desktop-portal) and “Show in folder”. Turn it off to give all of that back to Dolphin."), defFm));

        p.Children.Add(Ui.H2(Loc.T("Drag & drop")));
        p.Children.Add(SliderSetting(Loc.T("Open a folder while hovering"), 0.5, 6, 0.25, S.SpringDelaySeconds, " s", v => main.SetSpringDelay(v)));
        p.Children.Add(Ui.Sub(Loc.T("How long the pointer must stay on a folder during a drag before it opens (spring-loading) — in the file list, the sidebar and on tabs.")));

        p.Children.Add(Ui.H2(Loc.T("Settings backup")));
        var export = Ui.Dlg(Loc.T("Export settings"));
        export.Click += async (_, _) => await TransferSettingsAsync(false);
        var import = Ui.Dlg(Loc.T("Import settings"));
        import.Click += async (_, _) => await TransferSettingsAsync(true);
        var backupDescription = Ui.Sub(Loc.T("Includes sidebar, tabs and server settings. Passwords, tokens and key files stay outside the backup."));
        backupDescription.TextWrapping = TextWrapping.Wrap;
        var backupActions = new WrapPanel();
        foreach (var button in new[] { export, import })
        {
            button.Margin = new Thickness(0, 0, 8, 6);
            backupActions.Children.Add(button);
        }
        p.Children.Add(Ui.Row(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = Loc.T("Settings and saved servers"), TextWrapping = TextWrapping.Wrap },
                backupDescription,
                backupActions,
            },
        }));

    }

    /// <summary>The "i" next to "Show Git status": what each dot colour means.</summary>
    static Button GitInfoButton()
    {
        var box = new StackPanel { Width = 400, Spacing = 10 };
        box.Children.Add(Ui.Text(Loc.T("What the dots mean"), 13.5, FontWeight.SemiBold));
        void Add(IBrush dot, string name, string text)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("20,*") };
            row.Children.Add(new Avalonia.Controls.Shapes.Ellipse
            {
                Width = 9, Height = 9, Fill = dot, Margin = new Thickness(0, 5, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            });
            var words = new StackPanel { Children = { Ui.Text(Loc.T(name)), Ui.Sub(Loc.T(text)) } };
            Grid.SetColumn(words, 1);
            row.Children.Add(words);
            box.Children.Add(row);
        }
        Add(FileItem.GitModBrush, "Modified", "Changed since the last commit and not staged yet.");
        Add(FileItem.GitNewBrush, "New", "Git doesn't track this file or folder yet.");
        Add(FileItem.GitStagedBrush, "Staged", "Will be part of the next commit (git add).");
        Add(FileItem.GitConflictBrush, "Conflict", "Two versions contradict each other and have to be merged by hand.");
        box.Children.Add(Ui.Line());
        box.Children.Add(Ui.Sub(Loc.T("Point at a dot to see why it is there.")));
        box.Children.Add(Ui.Sub(Loc.T("No dot: unchanged, or ignored by Git.")));
        box.Children.Add(Ui.Sub(Loc.T("A folder shows the most important status inside it: conflict, then modified, staged, new.")));
        box.Children.Add(Ui.Sub(Loc.T("The branch is shown at the top right. ↑2 means 2 commits not pushed yet, ↓2 means 2 commits not pulled yet. An orange dot there means there are uncommitted changes.")));
        box.Children.Add(Ui.Sub(Loc.T("After a commit in a terminal, press F5 to update the dots. The tree view shows no dots.")));

        var b = Ui.Icon("\ue946", 13, Loc.T("What the dots mean"));
        b.Width = b.Height = 22;
        b.Flyout = new Flyout { Content = box, Placement = PlacementMode.Top };
        return b;
    }

    StackPanel customSectionsPanel;

    /// <summary>One row per user-made sidebar section: name field + delete button.</summary>
    void BuildCustomSectionRows()
    {
        if (customSectionsPanel == null) return;
        customSectionsPanel.Children.Clear();
        foreach (var cs in S.CustomSections.ToList())
        {
            var section = cs;
            var name = Ui.Field(section.Name);
            name.TextChanged += (_, _) => main.RenameCustomSection(section.Id, name.Text);
            ToolTip.SetTip(name, Loc.T("Name of the section"));
            var del = Ui.Icon("\ue74d", 14, Loc.T("Delete section"));
            del.Click += (_, _) => { main.RemoveCustomSection(section.Id); BuildCustomSectionRows(); };
            var dock = new DockPanel();
            DockPanel.SetDock(del, Dock.Right);
            dock.Children.Add(del);
            var count = new TextBlock
            {
                Text = section.Paths.Count + " " + Loc.T("folders"),
                Foreground = this.FindResource("MutedBrush") as IBrush,
                FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 10, 0)
            };
            DockPanel.SetDock(count, Dock.Right);
            dock.Children.Add(count);
            dock.Children.Add(name);
            customSectionsPanel.Children.Add(Ui.Row(dock, new Thickness(14, 9), new Thickness(0, 0, 0, 6)));
        }
    }

    static Border SegIn(params RadioButton[] b)
    {
        var bar = Ui.SegBar(b);
        bar.Brush(Border.BackgroundProperty, "ContentBg");
        return bar;
    }

    // =====================================================================
    // Network
    // =====================================================================
    void BuildNetwork()
    {
        var p = pageNetwork;
        p.Children.Add(Ui.H1(Loc.T("Network")));
        p.Children.Add(Ui.Sub(Loc.T("Saved servers live in the sidebar's Network section — right-click one to edit, disconnect or remove it.")));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0), Spacing = 10 };
        var connect = Ui.Dlg(Loc.T("Connect to server…"));
        connect.Click += (_, _) => { Close(); main.OpenConnectDialog(); };
        var redetect = Ui.Dlg(Loc.T("Re-detect cloud folders"));
        redetect.Click += (_, _) => main.RedetectNetwork();
        buttons.Children.Add(connect);
        buttons.Children.Add(redetect);
        p.Children.Add(buttons);
        p.Children.Add(Ui.H2(Loc.T("Trusted SSH servers")));
        p.Children.Add(Ui.Sub(Loc.T("Orbit remembers each server's identity the first time you connect and warns you if it changes. Forget a server if it was reinstalled."), new Thickness(0, 0, 0, 10)));
        knownHostsPanel = new StackPanel();
        p.Children.Add(knownHostsPanel);
        BuildKnownHosts();
    }

    void BuildKnownHosts()
    {
        if (knownHostsPanel == null) return;
        knownHostsPanel.Children.Clear();
        if (S.KnownHosts.Count == 0)
        {
            knownHostsPanel.Children.Add(Ui.Sub(Loc.T("None yet — they appear here after your first SFTP connection.")));
            return;
        }
        foreach (var kv in S.KnownHosts.OrderBy(k => k.Key))
        {
            var host = kv.Key;
            var dock = new DockPanel();
            var forget = Ui.Dlg(Loc.T("Forget"));
            forget.MinWidth = 0;
            forget.Click += (_, _) =>
            {
                S.KnownHosts.Remove(host);
                main.SaveSettingsSoon();
                BuildKnownHosts();
            };
            forget.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(forget, Dock.Right);
            dock.Children.Add(forget);
            var info = new StackPanel();
            info.Children.Add(new TextBlock { Text = host.Trim('[').Replace("]:", " : ") });
            var fp = new TextBlock { Text = kv.Value, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis }.Brush(TextBlock.ForegroundProperty, "MutedBrush");
            fp.FontFamily = (FontFamily)Application.Current!.FindResource("MonoFont")!;
            info.Children.Add(fp);
            dock.Children.Add(info);
            knownHostsPanel.Children.Add(Ui.Row(dock));
        }
    }

    // =====================================================================
    // Shortcuts (click, then press keys)
    // =====================================================================
    string capturingId;

    void BuildShortcuts()
    {
        var p = pageShortcuts;
        var head = new DockPanel();
        var reset = Ui.Dlg(Loc.T("Reset all"));
        reset.VerticalAlignment = VerticalAlignment.Center;
        reset.Click += (_, _) =>
        {
            capturingId = null;
            MainWindow.ResetShortcuts();
            main.SaveSettingsSoon();
            BuildShortcutRows();
            keyNote.Text = Loc.T("All shortcuts are back to their defaults.");
            keyNote.IsVisible = true;
        };
        DockPanel.SetDock(reset, Dock.Right);
        head.Children.Add(reset);
        head.Children.Add(Ui.H1(Loc.T("Keyboard shortcuts")));
        p.Children.Add(head);
        p.Children.Add(Ui.Sub(Loc.T("Click a shortcut, then press the new keys. Esc cancels, Backspace removes it.")));
        keyNote = Ui.Sub("", new Thickness(0, 6, 0, 0)).Brush(TextBlock.ForegroundProperty, "AccentBrush");
        keyNote.IsVisible = false;
        p.Children.Add(keyNote);
        shortcutRows = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        p.Children.Add(shortcutRows);
        BuildShortcutRows();
        p.Children.Add(Ui.H2(Loc.T("Fixed")));
        p.Children.Add(Ui.Sub(Loc.T("Built in, so they always work the same way."), new Thickness(0, -4, 0, 8)));
        var mono = (FontFamily)Application.Current!.FindResource("MonoFont")!;
        foreach (var (label, keys) in MainWindow.FixedShortcuts)
        {
            var dock = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var box = new Border { MinWidth = 170, Height = 30, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(8, 0),
                Child = new TextBlock { Text = keys, FontFamily = mono, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }.Brush(TextBlock.ForegroundProperty, "MutedBrush") };
            box.Brush(Border.BackgroundProperty, "ContentBg").Brush(Border.BorderBrushProperty, "LineBrush");
            DockPanel.SetDock(box, Dock.Right);
            dock.Children.Add(box);
            dock.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
            p.Children.Add(dock);
        }
    }

    void BuildShortcutRows()
    {
        shortcutRows.Children.Clear();
        string group = null;
        var mono = (FontFamily)Application.Current!.FindResource("MonoFont")!;
        foreach (var s in MainWindow.Shortcuts)
        {
            if (s.Group != group)
            {
                group = s.Group;
                shortcutRows.Children.Add(new TextBlock { Text = group, FontWeight = FontWeight.SemiBold, FontSize = 13, Margin = new Thickness(0, 16, 0, 8) }.Brush(TextBlock.ForegroundProperty, "SectionBrush"));
            }
            var gesture = MainWindow.GestureFor(s.Id);
            bool custom = AppSettings.Current.Keymap.ContainsKey(s.Id);
            bool capturing = capturingId == s.Id;
            var btn = new Button
            {
                Classes = { "dlg" }, MinWidth = 170, Padding = new Thickness(12, 5), Tag = s.Id, Focusable = false,
                Content = capturing ? new TextBlock { Text = Loc.T("Press keys…"), FontStyle = FontStyle.Italic }
                                    : new TextBlock { Text = MainWindow.PrettyGesture(gesture), FontFamily = mono, FontSize = 12.5 }
            };
            ToolTip.SetTip(btn, custom ? $"Changed from {MainWindow.PrettyGesture(s.Default)} — click to change" : Loc.T("Click, then press the new keys"));
            if (custom || capturing) btn.Brush(Button.BorderBrushProperty, "AccentBrush");
            btn.Click += (sender, _) =>
            {
                capturingId = (string)((Control)sender!).Tag;
                keyNote.IsVisible = false;
                BuildShortcutRows();
                Focus();
            };
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(btn, Dock.Right);
            row.Children.Add(btn);
            row.Children.Add(new TextBlock { Text = s.Label, VerticalAlignment = VerticalAlignment.Center });
            shortcutRows.Children.Add(row);
        }
    }

    void Settings_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (capturingId == null)
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            return;
        }
        e.Handled = true;
        var key = e.Key;
        var m = e.KeyModifiers;
        if (key == Key.Escape && m == KeyModifiers.None) { capturingId = null; BuildShortcutRows(); return; }
        string gesture;
        if ((key == Key.Back || key == Key.Delete) && m == KeyModifiers.None && capturingId != "delete") gesture = "";
        else
        {
            gesture = MainWindow.GestureFrom(key, m);
            if (gesture == null) return; // only a modifier so far — keep waiting
        }
        var label = MainWindow.Shortcuts.First(s => s.Id == capturingId).Label;
        var displaced = MainWindow.SetGesture(capturingId, gesture);
        main.SaveSettingsSoon();
        capturingId = null;
        BuildShortcutRows();
        keyNote.Text = gesture.Length == 0
            ? $"“{label}” no longer has a shortcut."
            : $"“{label}” is now {MainWindow.PrettyGesture(gesture)}." + (displaced != null ? $" It was used by “{displaced}”, which now has none." : "");
        keyNote.IsVisible = true;
    }

    // =====================================================================
    // About
    // =====================================================================
    void BuildAbout()
    {
        var p = pageAbout;
        // animated logo: a planet orbiting the Orbit mark
        var logo = new Grid { Width = 104, Height = 104, Margin = new Thickness(0, 0, 24, 0), VerticalAlignment = VerticalAlignment.Center };
        var glow = new Ellipse { Width = 70, Height = 70, Opacity = 0.18, Effect = new BlurEffect { Radius = 22 } }.Brush(Shape.FillProperty, "AccentBrush");
        logo.Children.Add(glow);
        logo.Children.Add(new Ellipse { Width = 96, Height = 96, StrokeThickness = 1.5, StrokeDashArray = new Avalonia.Collections.AvaloniaList<double> { 2, 3 } }.Brush(Shape.StrokeProperty, "LineBrush"));
        var mark = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(13), Child = new Ellipse { Width = 16, Height = 16 }.Brush(Shape.FillProperty, "PanelBg") };
        logo.Children.Add(mark.Brush(Border.BackgroundProperty, "AccentBrush"));
        var orbit = new Canvas { Width = 104, Height = 104, RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative) };
        var spin = new RotateTransform();
        orbit.RenderTransform = spin;
        var moon = new Ellipse { Width = 14, Height = 14, StrokeThickness = 2 }.Brush(Shape.FillProperty, "SelBorderBrush").Brush(Shape.StrokeProperty, "PanelBg");
        Canvas.SetLeft(moon, 45); Canvas.SetTop(moon, -1);
        orbit.Children.Add(moon);
        logo.Children.Add(orbit);
        var clock = Stopwatch.StartNew();
        var anim = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) =>
        {
            if (!pageAbout.IsVisible) return;
            double s = clock.Elapsed.TotalSeconds;
            spin.Angle = s / 7 * 360 % 360;
            glow.Opacity = 0.10 + 0.22 * (0.5 - 0.5 * Math.Cos(s / 2.4 * Math.PI));
        });
        Closed += (_, _) => anim.Stop();

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = "Orbit", FontSize = 26, FontWeight = FontWeight.SemiBold });
        text.Children.Add(Ui.Sub($"Version {AppInfo.VersionText}  ·  .NET {Environment.Version.ToString(2)}  ·  {(Environment.Is64BitProcess ? "64-bit" : "32-bit")}  ·  Linux"));
        text.Children.Add(Ui.Sub(Loc.T("A fast, modern file manager for Linux."), new Thickness(0, 2, 0, 0)));
        var hero = new DockPanel();
        hero.Children.Add(logo);
        hero.Children.Add(text);
        p.Children.Add(Ui.Row(hero, new Thickness(24, 22), new Thickness(0, 4, 0, 8)));

        p.Children.Add(Ui.H2(Loc.T("Updates")));
        updateBtn = Ui.Dlg(Loc.T("Check for updates"));
        updateTitle = new TextBlock { Text = Loc.T("Check whether a newer Orbit is available") };
        updateText = Ui.Sub(Loc.T("Looks at the latest release on GitHub."));
        var udock = new DockPanel();
        updateBtn.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(updateBtn, Dock.Right);
        udock.Children.Add(updateBtn);
        var ut = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        ut.Children.Add(updateTitle);
        ut.Children.Add(updateText);
        ut.Children.Add(Ui.Sub(Loc.T("Source: Orbit Linux fork")));
        udock.Children.Add(ut);
        p.Children.Add(Ui.Row(udock));
        updateBtn.Click += async (_, _) =>
        {
            if (updateDownloadUrl != null) { AppInfo.OpenUrl(updateDownloadUrl); return; }
            updateBtn.IsEnabled = false;
            updateBtn.Content = Loc.T("Checking…");
            var r = await AppInfo.CheckForUpdateAsync();
            updateBtn.IsEnabled = true;
            updateTitle.Text = r.UpdateAvailable ? "Update available" : Loc.T("Check whether a newer Orbit is available");
            updateText.Text = r.Message;
            if (r.UpdateAvailable && r.DownloadUrl != null)
            {
                updateDownloadUrl = r.DownloadUrl;
                updateBtn.Content = "Download " + r.LatestVersion;
            }
            else updateBtn.Content = Loc.T("Check again");
        };

        p.Children.Add(Ui.H2(Loc.T("Our fork")));
        var links = new WrapPanel();
        Button Link(string glyph, string label, Action click)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            if (glyph != null) sp.Children.Add(Ui.Glyph(glyph, 13, null, new Thickness(0, 0, 8, 0)));
            sp.Children.Add(new TextBlock { Text = label });
            var b = Ui.Dlg(null);
            b.Content = sp;
            b.Margin = new Thickness(0, 0, 10, 10);
            b.Click += (_, _) => click();
            links.Children.Add(b);
            return b;
        }
        if (AppInfo.HasRepo)
        {
            Link("", Loc.T("GitHub repository"), () => AppInfo.OpenUrl(AppInfo.RepoUrl));
            Link("", Loc.T("Report a bug"), () => AppInfo.OpenUrl(AppInfo.RepoUrl.TrimEnd('/') + "/issues/new"));
        }
        Link(null, Loc.T("Open settings folder"), () =>
        {
            Directory.CreateDirectory(AppSettings.Dir);
            try { Shell.OpenInFileManager(AppSettings.Dir); } catch { }
        });
        p.Children.Add(links);

        p.Children.Add(Ui.H2(Loc.T("Original project")));
        p.Children.Add(Ui.Sub(Loc.T("Based on Orbit by danny19862025 (MIT).")));
        links = new WrapPanel();
        Link("", Loc.T("Original repository"), () => AppInfo.OpenUrl(AppInfo.OriginalRepoUrl));
        if (AppInfo.CoffeeUrl.Length > 0)
            Link(null, Loc.T("Support the original author"), () => AppInfo.OpenUrl(AppInfo.CoffeeUrl));
        p.Children.Add(links);

        p.Children.Add(Ui.H2(Loc.T("Credits")));
        var credits = Ui.Sub(Loc.T("SSH.NET — SFTP support (MIT)\n") +
                             "SharpCompress — archives (MIT)\n" +
                             "Avalonia and Svg.Skia — interface and SVG rendering (MIT)\n" +
                             "Material Icon Theme by Philipp Kief and contributors — file icons (MIT)\n" +
                             "Fluent UI System Icons by Microsoft — interface icons (MIT)\n" +
                             "Catppuccin, Tokyo Night, Rosé Pine and Nord — colour palettes (MIT)");
        credits.LineHeight = 20;
        p.Children.Add(credits);
    }
}
