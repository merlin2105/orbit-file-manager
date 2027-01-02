using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace Orbit;

/// <summary>
/// KDE service menus (kio/servicemenus/*.desktop): extra context-menu actions such as Filelight's disk usage,
/// "Install font…", the pCloud document editor or user-defined scripts — the Linux counterpart of Dolphin's
/// context-menu plugins.
/// </summary>
public static class ServiceMenus
{
    public sealed class Action
    {
        public string Label;
        public string Icon;
        public string Exec;
        public string File;
        public bool Terminal;
    }

    sealed class Menu
    {
        public string File;
        public string Submenu;
        public List<string> Mimes = new();
        public int MaxUrls;
        public int MinUrls;
        public bool Terminal;
        public List<Action> Actions = new();
    }

    static List<Menu> cache;
    static readonly object gate = new();

    static IEnumerable<string> Dirs()
    {
        foreach (var d in new[] { Xdg.Data }.Concat(Xdg.DataDirs).Distinct())
        {
            yield return Path.Combine(d, "kio", "servicemenus");
            yield return Path.Combine(d, "kservices5", "ServiceMenus");
        }
    }

    static string Localized(Dictionary<string, string> keys, string name)
    {
        var lang = Loc.Language ?? "en";
        foreach (var l in new[] { lang, lang.Split('_')[0] })
            if (keys.TryGetValue($"{name}[{l}]", out var v) && !string.IsNullOrWhiteSpace(v)) return v.Trim();
        return keys.TryGetValue(name, out var plain) ? plain?.Trim() : null;
    }

    static Dictionary<string, Dictionary<string, string>> ReadIni(string file)
    {
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        Dictionary<string, string> cur = null;
        foreach (var raw in File.ReadLines(file))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var name = line[1..^1];
                if (!sections.TryGetValue(name, out cur)) sections[name] = cur = new Dictionary<string, string>(StringComparer.Ordinal);
                continue;
            }
            if (cur == null) continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            cur[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        return sections;
    }

    static List<Menu> Load()
    {
        lock (gate)
        {
            if (cache != null) return cache;
            var list = new List<Menu>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var dir in Dirs())
            {
                List<string> files;
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    files = Directory.EnumerateFiles(dir, "*.desktop", SearchOption.TopDirectoryOnly).ToList();
                }
                catch { continue; }
                foreach (var file in files)
                {
                    var id = Path.GetFileName(file);
                    if (!seen.Add(id)) continue; // user folder overrides the system one (dirs are searched in order)
                    try
                    {
                        var m = Parse(file);
                        if (m != null) list.Add(m);
                    }
                    catch { }
                }
            }
            return cache = list;
        }
    }

    static Menu Parse(string file)
    {
        var ini = ReadIni(file);
        if (!ini.TryGetValue("Desktop Entry", out var de)) return null;
        if (de.GetValueOrDefault("Hidden") == "true" || de.GetValueOrDefault("Type") != "Service") return null;
        var serviceTypes = (de.GetValueOrDefault("X-KDE-ServiceTypes") ?? de.GetValueOrDefault("ServiceTypes") ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToList();
        bool pluginType = serviceTypes.Contains("KonqPopupMenu/Plugin") || serviceTypes.Contains("KFileItemAction/Plugin");
        // KF5-era menus (e.g. filelight) omit the plugin marker: Type=Service + MimeType + Actions is enough then
        if (!pluginType && (serviceTypes.Count > 0 || !de.ContainsKey("MimeType") || !de.ContainsKey("Actions"))) return null;

        var m = new Menu { File = file, Submenu = Localized(de, "X-KDE-Submenu") };
        foreach (var t in serviceTypes)
            if (t.Contains('/') && t != "KonqPopupMenu/Plugin" && t != "KFileItemAction/Plugin") m.Mimes.Add(t);
        foreach (var t in (de.GetValueOrDefault("MimeType") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            m.Mimes.Add(t.Trim());
        int.TryParse(de.GetValueOrDefault("X-KDE-MaxNumberOfUrls"), out m.MaxUrls);
        int.TryParse(de.GetValueOrDefault("X-KDE-MinNumberOfUrls"), out m.MinUrls);
        m.Terminal = de.GetValueOrDefault("Terminal") == "true";
        // protocol restriction: we only offer local files
        var protos = (de.GetValueOrDefault("X-KDE-Protocols") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).ToList();
        if (protos.Count > 0 && !protos.Contains("file") && !protos.Contains("all")) return null;

        var actionIds = (de.GetValueOrDefault("Actions") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(a => a.Trim()).ToList();
        if (actionIds.Count == 0 && !string.IsNullOrEmpty(de.GetValueOrDefault("Exec")))
            actionIds.Add(""); // KDE4 style: the action lives in [Desktop Entry] itself

        foreach (var id in actionIds)
        {
            var keys = id.Length == 0 ? de : ini.TryGetValue("Desktop Action " + id, out var sec) ? sec : null;
            if (keys == null) continue;
            var exec = keys.GetValueOrDefault("Exec");
            var label = Localized(keys, "Name");
            if (string.IsNullOrWhiteSpace(exec) || string.IsNullOrWhiteSpace(label)) continue;
            var tryExec = keys.GetValueOrDefault("TryExec");
            if (!string.IsNullOrWhiteSpace(tryExec) && IconService.Which(tryExec) == null) continue;
            m.Actions.Add(new Action
            {
                Label = label, Icon = keys.GetValueOrDefault("Icon"), Exec = exec, File = file,
                Terminal = m.Terminal || keys.GetValueOrDefault("Terminal") == "true"
            });
        }
        return m.Actions.Count > 0 ? m : null;
    }

    static bool MimeMatches(string mime, string pattern)
    {
        if (pattern == "*" || pattern == "") return true;
        if (pattern.EndsWith("/*")) return mime.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase);
        return string.Equals(mime, pattern, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The service-menu actions that apply to (at least) one of the given local paths.</summary>
    public static List<Action> For(IList<string> paths)
    {
        var result = new List<Action>();
        if (paths == null || paths.Count == 0) return result;
        var mimes = new List<string>();
        foreach (var p in paths)
        {
            try
            {
                bool dir;
                try { dir = Directory.Exists(p); } catch { dir = false; }
                mimes.Add(dir ? "inode/directory" : Mime.ForName(Path.GetFileName(p)));
            }
            catch { mimes.Add(""); }
        }
        foreach (var m in Load())
        {
            if (m.MaxUrls > 0 && paths.Count > m.MaxUrls) continue;
            if (m.MinUrls > 0 && paths.Count < m.MinUrls) continue;
            bool match = m.Mimes.Count == 0 || mimes.Any(mi => m.Mimes.Any(pat => MimeMatches(mi, pat)));
            if (!match) continue;
            foreach (var a in m.Actions) result.Add(a);
        }
        return result.OrderBy(a => a.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Replays a desktop-entry Exec line for these files (field codes %f %F %u %U %c %k %i %%).</summary>
    public static ProcessStartInfo BuildStartInfo(Action a, IList<string> paths)
    {
        var tokens = SplitCommand(a.Exec);
        var args = new List<string>();
        var sb = new StringBuilder();
        bool have = false;
        void Flush() { if (have) { args.Add(sb.ToString()); sb.Clear(); have = false; } }
        string first = paths.Count > 0 ? paths[0] : "";
        // file names inside a script ("sh -c '… %f'") go in as environment variables: pasted into the text, a name
        // like "a$(command).png" would be executed
        var env = new Dictionary<string, string>();
        string firstUri = paths.Count > 0 ? IconService.FileUri(paths[0]) : "";
        for (int t = 0; t < tokens.Count; t++)
        {
            var tok = tokens[t];
            if (IsShellScript(tokens, t))
            {
                args.Add(FillScript(tok, a, paths, env));
                continue;
            }
            for (int i = 0; i < tok.Length; i++)
            {
                char c = tok[i];
                if (c != '%' || i + 1 >= tok.Length) { sb.Append(c); have = true; continue; }
                char code = tok[++i];
                switch (code)
                {
                    case 'f': sb.Append(first); have = true; break;
                    case 'F': Flush(); foreach (var p in paths) args.Add(p); break;
                    case 'u': sb.Append(firstUri); have = true; break;
                    case 'U': Flush(); foreach (var p in paths) args.Add(IconService.FileUri(p)); break;
                    case 'c': sb.Append(a.Label); have = true; break;
                    case 'k': sb.Append(a.File); have = true; break;
                    case 'i': if (!string.IsNullOrEmpty(a.Icon)) { Flush(); args.Add("--icon"); args.Add(a.Icon); } break;
                    case '%': sb.Append('%'); have = true; break;
                    default: break; // %d %D %n %N %v %m: deprecated, drop
                }
            }
            Flush();
        }
        Flush();
        if (args.Count == 0) return null;
        var psi = new ProcessStartInfo(args[0]) { UseShellExecute = false };
        for (int i = 1; i < args.Count; i++) psi.ArgumentList.Add(args[i]);
        foreach (var (k, v) in env) psi.Environment[k] = v;
        try
        {
            var firstPath = paths.Count > 0 ? paths[0] : null;
            if (!string.IsNullOrEmpty(firstPath))
                psi.WorkingDirectory = Directory.Exists(firstPath) ? firstPath : Path.GetDirectoryName(firstPath) ?? "";
        }
        catch { }
        return psi;
    }

    static readonly HashSet<string> Shells = new(StringComparer.Ordinal) { "sh", "bash", "dash", "zsh", "ksh", "fish" };

    /// <summary>True for the script in "sh -c SCRIPT", also behind env, sudo, a terminal and the like.</summary>
    static bool IsShellScript(List<string> tokens, int t)
    {
        if (t < 2 || !tokens[t - 1].StartsWith('-') || tokens[t - 1].StartsWith("--") || !tokens[t - 1].EndsWith('c')) return false;
        int shell = t - 2;
        while (shell > 0 && tokens[shell].StartsWith('-')) shell--;
        return Shells.Contains(Path.GetFileName(tokens[shell]));
    }

    static string FillScript(string script, Action a, IList<string> paths, Dictionary<string, string> env)
    {
        var sb = new StringBuilder();
        char quote = '\0';
        string Var(string name, string value)
        {
            env[name] = value;
            return quote switch { '"' => "$" + name, '\'' => "'\"$" + name + "\"'", _ => "\"$" + name + "\"" };
        }
        // in double quotes, a following letter must not become part of the variable's name
        string Many(string name, Func<string, string> value) => string.Join(" ", paths.Select((p, n) => Var(name + n + "_", value(p))));
        for (int i = 0; i < script.Length; i++)
        {
            char c = script[i];
            if (c == '%' && i + 1 < script.Length)
            {
                char code = script[++i];
                char next = i + 1 < script.Length ? script[i + 1] : ' ';
                string put = code switch
                {
                    'f' => paths.Count > 0 ? Var("ORBIT_FILE", paths[0]) : "",
                    'u' => paths.Count > 0 ? Var("ORBIT_URL", IconService.FileUri(paths[0])) : "",
                    'F' => Many("ORBIT_FILE", p => p),
                    'U' => Many("ORBIT_URL", IconService.FileUri),
                    'c' => Var("ORBIT_LABEL", a.Label ?? ""),
                    'k' => Var("ORBIT_DESKTOP_FILE", a.File ?? ""),
                    'i' => string.IsNullOrEmpty(a.Icon) ? "" : "--icon " + Var("ORBIT_ICON", a.Icon),
                    '%' => "%",
                    _ => "",
                };
                if (quote == '"' && put.Length > 1 && (char.IsAsciiLetterOrDigit(next) || next == '_')) put += "\"\"";
                sb.Append(put);
                continue;
            }
            sb.Append(c);
            if (c == '\\' && quote != '\'' && i + 1 < script.Length && script[i + 1] != '%') sb.Append(script[++i]);
            else if (quote == '\0' && c is '"' or '\'' && quote == '\0') quote = c;
            else if (c == quote) quote = '\0';
        }
        return sb.ToString();
    }

    /// <summary>Runs the action on these paths; returns an error message or null.</summary>
    public static string Run(Action a, IList<string> paths)
    {
        try
        {
            var psi = BuildStartInfo(a, paths);
            if (psi == null) return Loc.T("The action has no command.");
            Process.Start(psi);
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Splits an Exec line into arguments, honouring single/double quotes and backslash escapes.</summary>
    static List<string> SplitCommand(string cmd)
    {
        var result = new List<string>();
        var cur = new StringBuilder();
        bool inToken = false, single = false, dbl = false;
        for (int i = 0; i < cmd.Length; i++)
        {
            char c = cmd[i];
            if (single) { if (c == '\'') single = false; else cur.Append(c); continue; }
            if (dbl) { if (c == '"') dbl = false; else if (c == '\\' && i + 1 < cmd.Length && (cmd[i + 1] == '"' || cmd[i + 1] == '\\')) cur.Append(cmd[++i]); else cur.Append(c); continue; }
            if (c == '\'') { single = true; inToken = true; continue; }
            if (c == '"') { dbl = true; inToken = true; continue; }
            if (char.IsWhiteSpace(c)) { if (inToken) { result.Add(cur.ToString()); cur.Clear(); inToken = false; } continue; }
            if (c == '\\' && i + 1 < cmd.Length) { cur.Append(cmd[++i]); inToken = true; continue; }
            cur.Append(c);
            inToken = true;
        }
        if (inToken) result.Add(cur.ToString());
        return result;
    }
}
