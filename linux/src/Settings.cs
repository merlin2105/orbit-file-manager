using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Orbit;

/// <summary>All settings, in the same JSON format as the Windows app: ~/.config/Orbit/settings.json.</summary>
public sealed class AppSettings
{
    public static AppSettings Current { get; private set; } = new();

    public static string Dir => Path.Combine(Xdg.Config, "Orbit");
    static string FilePath => Path.Combine(Dir, "settings.json");

    public List<string> Bookmarks { get; set; } = new();
    public List<string> Recent { get; set; } = new();
    public Dictionary<string, List<string>> Tags { get; set; } = new(StringComparer.Ordinal);
    public List<string> Dropzone { get; set; } = new();
    public List<string> OpenTabs { get; set; } = new();
    public int ActiveTab { get; set; }
    public bool ShowHidden { get; set; }
    /// <summary>Tile zoom of the grid view, 0.6–2.0 (1.0 = the shipped 118×126 tiles with 64 px icons).</summary>
    public double IconZoom { get; set; } = 1.0;
    /// <summary>Right-hand information panel (F11).</summary>
    public bool InfoPanel { get; set; }
    public double InfoPanelWidth { get; set; } = 300;
    /// <summary>Add the recursive size of the selected folders to the "N selected · size" total (on by default).</summary>
    public bool SumFolderSizes { get; set; } = true;
    public string ViewMode { get; set; } = "grid";
    public string SortBy { get; set; } = "name";
    public bool SortDesc { get; set; }
    /// <summary>Dolphin's "Ordner zuerst": folders stay above files, whatever the direction.</summary>
    public bool FoldersFirst { get; set; } = true;
    /// <summary>Dolphin's "Versteckte Dateien zuletzt": hidden items after everything else.</summary>
    public bool HiddenLast { get; set; }
    /// <summary>Show a top section above Folders with items added within RecentAddedMinutes.</summary>
    public bool ShowRecentAdded { get; set; } = true;
    /// <summary>Time window in minutes for the "Recently added" section (1–1440, default 15).</summary>
    public int RecentAddedMinutes { get; set; } = 15;
    /// <summary>The "Recently added" section also lists new items from all subfolders.</summary>
    public bool RecentAddedSubfolders { get; set; }
    /// <summary>How long the pointer must rest on a folder during a drag before it opens (spring-loading), in seconds. 2 is the default.</summary>
    public double SpringDelaySeconds { get; set; } = 2.0;
    /// <summary>Sidebar text size in px; 13.5 is the shipped default.</summary>
    public double SidebarFontSize { get; set; } = 13.5;
    /// <summary>Sidebar row height in px; 34 is the shipped default.</summary>
    public double SidebarRowHeight { get; set; } = 34;
    /// <summary>UI language: "en" or "de".</summary>
    public string Language { get; set; } = "en";
    /// <summary>none, sort, name, size, modified, created, accessed, type, tags.</summary>
    public string GroupBy { get; set; } = "none";
    public double Width { get; set; } = 1240;
    public double Height { get; set; } = 800;
    public double? Left { get; set; }
    public double? Top { get; set; }
    public bool Maximized { get; set; }
    public double SidebarWidth { get; set; } = 250;
    public bool SidebarCollapsed { get; set; }
    public Dictionary<string, bool> Sections { get; set; } = new();
    public string Theme { get; set; } = "Merlin Dark";
    public bool Translucent { get; set; }
    /// <summary>How see-through the window is when Translucent is on, 5–90 %.</summary>
    public int Transparency { get; set; } = 15;
    public bool RestoreTabs { get; set; } = true;
    public string SplitPath { get; set; }
    public double SplitWidth { get; set; } = 460;
    public List<string> CustomPlaces { get; set; } = new();
    public List<string> HiddenSections { get; set; } = new();
    /// <summary>Order of the sidebar sections, top to bottom (Places, Bookmarks, Tags, Drives, Network, Recent, custom:*).</summary>
    public List<string> SectionOrder { get; set; } = new();
    /// <summary>Show local Git branch and subtle status dots (modified, untracked, ahead) on folders and files.</summary>
    public bool ShowGitStatus { get; set; } = true;
    public double SettingsWidth { get; set; } = 880;
    public double SettingsHeight { get; set; } = 640;
    /// <summary>User-made sidebar sections: a name and the folders pinned into them.</summary>
    public List<CustomSection> CustomSections { get; set; } = new();
    /// <summary>Saved searches ("Smart Folders") shown in the sidebar. Null triggers starter presets on first run.</summary>
    public List<SavedSearch> SavedSearches { get; set; }
    /// <summary>Saved tab-session workspaces shown in the sidebar and Command Palette.</summary>
    public List<WorkspaceEntry> Workspaces { get; set; } = new();
    /// <summary>Themes the user made in the theme editor or imported.</summary>
    public List<ThemeDef> CustomThemes { get; set; } = new();
    /// <summary>Order of the Places entries after a drag &amp; drop (place:&lt;path&gt;, pin:&lt;path&gt;, trash).</summary>
    public List<string> PlacesOrder { get; set; } = new();
    public Dictionary<string, string> Keymap { get; set; } = new();
    public string IconPack { get; set; } = Orbit.IconPack.Merlin;
    public string CustomIconTheme { get; set; }
    public bool PackThumbnails { get; set; } = true;
    /// <summary>Grid view shows the desktop's 3D preview for STL, OBJ, 3MF and similar files.</summary>
    public bool ModelThumbnails { get; set; } = true;
    public List<ServerEntry> Servers { get; set; } = new();
    /// <summary>SSH host keys the user has accepted: "[host]:port" → "type SHA256:fingerprint".</summary>
    public Dictionary<string, string> KnownHosts { get; set; } = new();
    /// <summary>Details view column widths: name, date, type, size.</summary>
    /// <summary>Widths of the details columns: name, date, type, size, permissions, owner.</summary>
    public double[] Columns { get; set; }
    /// <summary>Visible details columns besides the always-shown Name: date, type, size, perm, owner.</summary>
    public List<string> VisibleColumns { get; set; } = new() { "date", "type", "size" };

    static string PendingRestore => Path.Combine(Dir, "settings-restore.json");
    static readonly JsonSerializerOptions BackupJson = new() { WriteIndented = true };
    sealed record SettingsBackup(string Format, int Version, AppSettings Settings);
    const string BackupFormat = "Orbit.Linux.Settings";

    internal static System.Threading.Tasks.Task ExportAsync(Stream stream) =>
        JsonSerializer.SerializeAsync(stream, new SettingsBackup(BackupFormat, 1, Current), BackupJson);

    internal static async System.Threading.Tasks.Task<AppSettings> ReadBackupAsync(Stream stream)
    {
        var backup = await JsonSerializer.DeserializeAsync<SettingsBackup>(stream);
        if (backup?.Format != BackupFormat || backup.Version != 1 || backup.Settings == null)
            throw new InvalidDataException(Loc.T("Invalid settings backup"));
        backup.Settings.Normalize();
        return backup.Settings;
    }

    internal static void StageRestore(AppSettings settings)
    {
        Directory.CreateDirectory(Dir);
        var temporary = PendingRestore + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(settings, BackupJson));
        File.Move(temporary, PendingRestore, true);
    }

    internal static void RestorePending()
    {
        try
        {
            if (!File.Exists(PendingRestore)) return;
            if (File.Exists(FilePath)) File.Copy(FilePath, Path.Combine(Dir, "settings-before-import.json"), true);
            File.Move(PendingRestore, FilePath, true);
        }
        catch (IOException ex) { LogError(ex); }
        catch (UnauthorizedAccessException ex) { LogError(ex); }
    }

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath))
                Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch (Exception ex)
        {
            LogError(ex);
            // keep the unreadable file (the next save would overwrite it) and go on with the last one that worked
            Current = null;
            try
            {
                var kept = Path.Combine(Dir, $"settings-unreadable-{DateTime.Now:yyyyMMdd-HHmmss}.json");
                File.Copy(FilePath, kept, true);
                LoadProblem = kept;
            }
            catch { LoadProblem = FilePath; }
            try { if (File.Exists(LastGood)) Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(LastGood)); } catch { }
            Current ??= new AppSettings();
            Current.Normalize();
            return;
        }
        Current.Normalize();
        try { if (File.Exists(FilePath)) File.Copy(FilePath, LastGood, true); } catch { }
    }

    static string LastGood => Path.Combine(Dir, "settings-last-good.json");

    /// <summary>Set when the settings couldn't be read at startup: where the unreadable file was kept.</summary>
    public static string LoadProblem;

    internal void Normalize()
    {
        Bookmarks ??= new();
        Recent ??= new();
        Dropzone ??= new();
        OpenTabs ??= new();
        Sections ??= new();
        Servers ??= new();
        KnownHosts ??= new();
        CustomPlaces ??= new();
        HiddenSections ??= new();
        PlacesOrder ??= new();
        CustomSections ??= new();
        if (SavedSearches == null)
        {
            SavedSearches = new List<SavedSearch>
            {
                new() { Id = "pdfs-30d", Name = "PDFs (last 30 days)", Kind = "files", Scope = "all", Extensions = ".pdf", ModifiedDays = "30" },
                new() { Id = "large-500m", Name = "Files > 500 MB", Kind = "files", Scope = "all", MinMiB = "500" },
                new() { Id = "cad-models", Name = "CAD (.step / .3mf)", Kind = "files", Scope = "all", Extensions = ".step, .stp, .3mf" },
            };
        }
        SavedSearches.RemoveAll(s => s == null || string.IsNullOrWhiteSpace(s.Name));
        foreach (var ss in SavedSearches)
        {
            if (string.IsNullOrWhiteSpace(ss.Id)) ss.Id = Guid.NewGuid().ToString("N")[..8];
            if (ss.Kind is not ("all" or "folders" or "files")) ss.Kind = "files";
            if (ss.Scope is not ("all" or "here")) ss.Scope = "all";
        }
        Workspaces ??= new();
        Workspaces.RemoveAll(w => w == null || string.IsNullOrWhiteSpace(w.Name));
        foreach (var w in Workspaces)
        {
            if (string.IsNullOrWhiteSpace(w.Id)) w.Id = Guid.NewGuid().ToString("N")[..8];
            w.Tabs ??= new();
            w.Tabs = w.Tabs.Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        }
        CustomSections.RemoveAll(c => c == null);
        foreach (var cs in CustomSections)
        {
            if (string.IsNullOrWhiteSpace(cs.Id)) cs.Id = Guid.NewGuid().ToString("N")[..8];
            if (string.IsNullOrWhiteSpace(cs.Name)) cs.Name = "Section";
            cs.Paths ??= new List<string>();
            cs.Paths = cs.Paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToList();
        }
        // earlier builds saved the translated section names as hide keys; map them back to the real ids
        var hiddenFix = new Dictionary<string, string>
        {
            ["Lesezeichen"] = "Bookmarks", ["Stichwörter"] = "Tags", ["Laufwerke"] = "Drives",
            ["Netzwerk"] = "Network", ["Zuletzt"] = "Recent",
        };
        var allowedHidden = new List<string> { "Bookmarks", "Tags", "SmartFolders", "Workspaces", "Drives", "Network", "Recent", "Activity", "Dropzone" };
        foreach (var cs in CustomSections) allowedHidden.Add("custom:" + cs.Id);
        var fixedHidden = new List<string>();
        foreach (var h in HiddenSections)
        {
            var k = h != null && hiddenFix.TryGetValue(h, out var v) ? v : h;
            if (k != null && allowedHidden.Contains(k) && !fixedHidden.Contains(k)) fixedHidden.Add(k);
        }
        HiddenSections = fixedHidden;
        SectionOrder ??= new();
        string[] sectionKeys = { "Places", "Bookmarks", "Tags", "SmartFolders", "Workspaces", "Drives", "Network", "Recent" };
        var allowedKeys = new List<string>(sectionKeys);
        foreach (var cs in CustomSections) allowedKeys.Add("custom:" + cs.Id);
        var cleanOrder = new List<string>();
        foreach (var k in SectionOrder) if (allowedKeys.Contains(k) && !cleanOrder.Contains(k)) cleanOrder.Add(k);
        foreach (var k in allowedKeys) if (!cleanOrder.Contains(k)) cleanOrder.Add(k);
        SectionOrder = cleanOrder;
        Keymap ??= new();
        Servers.RemoveAll(s => s == null || string.IsNullOrWhiteSpace(s.Host));
        // Older versions could save an SSH server (port 22) as SMB, which can never connect — it's SFTP.
        foreach (var s in Servers) if (s.Protocol == "smb" && s.Port == 22) s.Protocol = "sftp";
        var themes = new List<ThemeDef>();
        foreach (var t in CustomThemes ?? new())
            if (Orbit.Themes.Clean(t) is { } ok && !Orbit.Themes.IsBuiltIn(ok.Name) && !themes.Exists(x => string.Equals(x.Name, ok.Name, StringComparison.OrdinalIgnoreCase))) themes.Add(ok);
        CustomThemes = themes;
        Theme = (themes.Find(x => string.Equals(x.Name, Theme, StringComparison.OrdinalIgnoreCase)) ?? Orbit.Themes.Find(Theme)).Name;
        Transparency = Math.Clamp(Transparency, 5, 90);
        RecentAddedMinutes = Math.Clamp(RecentAddedMinutes, 1, 1440);
        if (Orbit.IconPack.Find(IconPack) == null) IconPack = Orbit.IconPack.Merlin;
        var tags = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (Tags != null)
            foreach (var kv in Tags)
                if (kv.Value != null && kv.Value.Count > 0) tags[kv.Key] = kv.Value;
        Tags = tags;
        if (ViewMode is not ("details" or "tree" or "columns")) ViewMode = "grid";
        if (SortBy is not ("name" or "date" or "size" or "type")) SortBy = "name";
        if (Language is not ("en" or "de")) Language = "en";
        if (GroupBy is not ("none" or "sort" or "name" or "size" or "modified" or "created" or "accessed" or "type" or "tags"))
            GroupBy = "none";
        if (Width < 600 || double.IsNaN(Width)) Width = 1240;
        if (Height < 400 || double.IsNaN(Height)) Height = 800;
        if (SidebarWidth < 180 || SidebarWidth > 480 || double.IsNaN(SidebarWidth)) SidebarWidth = 250;
        if (double.IsNaN(SpringDelaySeconds) || SpringDelaySeconds < 0.3 || SpringDelaySeconds > 10) SpringDelaySeconds = 2.0;
        if (double.IsNaN(SidebarFontSize) || SidebarFontSize < 9 || SidebarFontSize > 22) SidebarFontSize = 13.5;
        if (double.IsNaN(SidebarRowHeight) || SidebarRowHeight < 22 || SidebarRowHeight > 64) SidebarRowHeight = 34;
        if (double.IsNaN(IconZoom) || IconZoom < 0.6 || IconZoom > 2) IconZoom = 1.0;
        if (Columns == null || Columns.Length != 6)
            Columns = Columns is { Length: 4 } c4
                ? new double[] { c4[0], c4[1], c4[2], c4[3], 120, 100 }
                : new double[] { 400, 170, 170, 100, 120, 100 };
        VisibleColumns ??= new() { "date", "type", "size" };
        VisibleColumns = VisibleColumns.Where(k => k is "date" or "type" or "size" or "perm" or "owner").Distinct().ToList();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, true);
        }
        catch { }
    }

    public static void LogError(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.AppendAllText(Path.Combine(Dir, "error.log"), $"[{DateTime.Now:u}] {ex}\n\n");
        }
        catch { }
    }
}

/// <summary>Files Orbit unpacks or downloads to open them: in a folder only you can read, and cleaned up after a few days.</summary>
public static class PrivateTemp
{
    const UnixFileMode Own = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    public static string Root
    {
        get
        {
            var dir = Path.Combine(Xdg.Cache, "Orbit", "temp");
            Directory.CreateDirectory(dir, Own);
            File.SetUnixFileMode(dir, Own);
            return dir;
        }
    }

    public static string NewFolder(string kind) =>
        Directory.CreateDirectory(Path.Combine(Root, kind, Guid.NewGuid().ToString("N")[..8])).FullName;

    /// <summary>Removes unpacked and copied items older than three days. Files opened from servers stay for 30 days, and
    /// those with changes that never reached the server for good.</summary>
    public static void CleanUp()
    {
        foreach (var kind in new[] { "extract", "clipboard" })
            try
            {
                var dir = new DirectoryInfo(Path.Combine(Root, kind));
                if (!dir.Exists) continue;
                foreach (var d in dir.EnumerateDirectories())
                    if (d.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-3)) try { FileOps.DeletePermanently(d.FullName); } catch { }
            }
            catch { }
        try
        {
            var servers = new DirectoryInfo(Path.Combine(Root, "sftp"));
            if (servers.Exists)
                foreach (var f in servers.EnumerateFiles("*", SearchOption.AllDirectories))
                    if (f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-30) && !UnsavedEdits.Has(f.FullName)) try { f.Delete(); } catch { }
        }
        catch { }
    }
}

/// <summary>Local copies of server files whose changes haven't reached the server yet. Kept on disk, so a restart doesn't forget them.</summary>
public static class UnsavedEdits
{
    static HashSet<string> paths;
    static string ListFile => Path.Combine(PrivateTemp.Root, "unsaved-edits.txt");

    static HashSet<string> Paths
    {
        get
        {
            if (paths != null) return paths;
            try { return paths = new HashSet<string>(File.Exists(ListFile) ? File.ReadAllText(ListFile).Split('\0', StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>(), StringComparer.Ordinal); }
            catch { return paths = new HashSet<string>(StringComparer.Ordinal); }
        }
    }

    public static bool Has(string local) { lock (typeof(UnsavedEdits)) return Paths.Contains(local) || (Stamps.TryGetValue(local, out var s) && Stamp(local) is { } now && now != s); }

    // what each opened file looked like when it last matched the server: a program can save it again while Orbit isn't running
    static Dictionary<string, string> stamps;
    static string StampFile => Path.Combine(PrivateTemp.Root, "opened-files.txt");

    static Dictionary<string, string> Stamps
    {
        get
        {
            if (stamps != null) return stamps;
            stamps = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                var parts = File.Exists(StampFile) ? File.ReadAllText(StampFile).Split('\0') : Array.Empty<string>();
                for (int i = 0; i + 1 < parts.Length; i += 2) stamps[parts[i]] = parts[i + 1];
            }
            catch { }
            return stamps;
        }
    }

    public static string Stamp(string local)
    {
        var f = new FileInfo(local);
        return f.Exists ? f.LastWriteTimeUtc.Ticks + ":" + f.Length : null;
    }

    /// <summary>The file was like this (see <see cref="Stamp"/>) when it was last loaded from or saved to the server.</summary>
    public static void Synced(string local, string stamp)
    {
        lock (typeof(UnsavedEdits))
        {
            Stamps[local] = stamp;
            foreach (var gone in Stamps.Keys.Where(p => !File.Exists(p)).ToList()) Stamps.Remove(gone);
            try { File.WriteAllText(StampFile, string.Join('\0', Stamps.SelectMany(s => new[] { s.Key, s.Value }))); } catch (Exception ex) { AppSettings.LogError(ex); }
        }
    }

    /// <summary>All files with changes that are missing on the server, except those you don't want to be reminded of.</summary>
    public static List<string> Open()
    {
        lock (typeof(UnsavedEdits))
            return Paths.Union(Stamps.Keys).Where(p => Stamp(p) is { } now && now != Stamps.GetValueOrDefault(p)).OrderBy(p => p, StringComparer.Ordinal).ToList();
    }

    public static void Set(string local, bool unsaved)
    {
        lock (typeof(UnsavedEdits))
        {
            if (!(unsaved ? Paths.Add(local) : Paths.Remove(local))) return;
            try { File.WriteAllText(ListFile, string.Join('\0', Paths)); } catch (Exception ex) { AppSettings.LogError(ex); }
        }
    }
}

/// <summary>XDG base directories.</summary>
public static class Xdg
{
    static string Env(string name, string fallback)
    {
        var v = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(v) || !Path.IsPathRooted(v) ? fallback : v;
    }

    public static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static string Config => Env("XDG_CONFIG_HOME", Path.Combine(Home, ".config"));
    public static string Data => Env("XDG_DATA_HOME", Path.Combine(Home, ".local", "share"));
    public static string Cache => Env("XDG_CACHE_HOME", Path.Combine(Home, ".cache"));
    public static string Runtime => Env("XDG_RUNTIME_DIR", Path.Combine(Path.GetTempPath(), "orbit-" + Environment.UserName));
    public static string[] DataDirs => (Environment.GetEnvironmentVariable("XDG_DATA_DIRS") is { Length: > 0 } d ? d : "/usr/local/share:/usr/share")
        .Split(':', StringSplitOptions.RemoveEmptyEntries);

    static Dictionary<string, string> userDirs;

    /// <summary>A folder from ~/.config/user-dirs.dirs (DESKTOP, DOWNLOAD, DOCUMENTS, MUSIC, PICTURES, VIDEOS…).</summary>
    public static string UserDir(string key, string fallbackName)
    {
        if (userDirs == null)
        {
            userDirs = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                var f = Path.Combine(Config, "user-dirs.dirs");
                if (File.Exists(f))
                    foreach (var line in File.ReadAllLines(f))
                    {
                        var l = line.Trim();
                        if (!l.StartsWith("XDG_") || !l.Contains('=')) continue;
                        var k = l[4..l.IndexOf('=')].Replace("_DIR", "");
                        var v = l[(l.IndexOf('=') + 1)..].Trim().Trim('"').Replace("$HOME", Home);
                        userDirs[k] = v;
                    }
            }
            catch { }
        }
        if (userDirs.TryGetValue(key, out var p) && !string.IsNullOrWhiteSpace(p) && p.TrimEnd('/') != Home) return p.TrimEnd('/');
        return Path.Combine(Home, fallbackName);
    }
}

/// <summary>A sidebar section the user made: a title and the folders pinned into it.</summary>
public sealed class CustomSection
{
    public string Id { get; set; }
    public string Name { get; set; }
    public List<string> Paths { get; set; } = new();
}

/// <summary>A saved search ("Smart Folder") pinned to the sidebar.</summary>
public sealed class SavedSearch
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Query { get; set; } = "";
    public string Kind { get; set; } = "files";
    public string Scope { get; set; } = "all";
    public string RootPath { get; set; } = "";
    public string Extensions { get; set; } = "";
    public string MinMiB { get; set; } = "";
    public string MaxMiB { get; set; } = "";
    public string ModifiedDays { get; set; } = "";
}

/// <summary>A saved tab session ("Workspace") that restores a set of tabs in one click.</summary>
public sealed class WorkspaceEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> Tabs { get; set; } = new();
    public int ActiveIndex { get; set; }
    public string SplitPath { get; set; } = "";
}
