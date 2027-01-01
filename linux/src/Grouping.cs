using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Orbit;

/// <summary>Dolphin-style section headers over a sorted file list.</summary>
public static class Grouping
{
    public static readonly (string Id, string Label)[] Modes =
    {
        ("none", Loc.T("None")),
        ("sort", Loc.T("Same as sort")),
        ("name", Loc.T("Name")),
        ("size", Loc.T("Size")),
        ("modified", Loc.T("Date modified")),
        ("created", Loc.T("Date created")),
        ("accessed", Loc.T("Date accessed")),
        ("type", Loc.T("Type")),
        ("tags", Loc.T("Tags")),
    };

    public static bool Active(string groupBy) => groupBy is not (null or "" or "none");

    public static bool RecentAddedActive() => AppSettings.Current.ShowRecentAdded && AppSettings.Current.RecentAddedMinutes > 0;

    public static DateTime RecentAddedCutoff(DateTime now) => now.AddMinutes(-Math.Clamp(AppSettings.Current.RecentAddedMinutes, 1, 1440));

    public static string RecentAddedTitle() => string.Format(Loc.T("Added in the last {0} min"), Math.Clamp(AppSettings.Current.RecentAddedMinutes, 1, 1440));

    public static bool IsRecentAdded(FileItem f, DateTime cutoff) =>
        !f.IsGroupHeader && !f.IsRemote && !f.IsRecycled && !f.InArchive && f.Added >= cutoff && f.Added.Year >= 1970;

    public static List<FileItem> Apply(List<FileItem> sorted, string groupBy, string sortBy, bool sortDesc, bool allowRecent = false, DateTime? now = null, ISet<string> collapsedGroups = null)
    {
        if (sorted.Count == 0) return sorted;

        List<FileItem> recent = null;
        List<FileItem> rest = sorted;
        if (allowRecent && RecentAddedActive())
        {
            var cutoff = RecentAddedCutoff(now ?? DateTime.Now);
            foreach (var f in sorted)
            {
                if (!IsRecentAdded(f, cutoff)) continue;
                recent ??= new List<FileItem>();
                recent.Add(f);
            }
            if (recent != null)
            {
                recent.Sort((a, b) =>
                {
                    int c = b.Added.CompareTo(a.Added);
                    if (c != 0) return c;
                    c = Natural.Compare(a.Name, b.Name);
                    return c != 0 ? c : string.CompareOrdinal(a.Name, b.Name);
                });
                rest = sorted.Where(f => !IsRecentAdded(f, cutoff)).ToList();
            }
        }

        if (!Active(groupBy))
        {
            if (recent == null) return sorted;
            bool recentCollapsed = collapsedGroups?.Contains("recent") == true;
            var plain = new List<FileItem>(sorted.Count + 2) { FileItem.GroupHeader(RecentAddedTitle(), "recent", recent.Count, recentCollapsed) };
            if (!recentCollapsed) plain.AddRange(recent);
            if (rest.Count > 0)
            {
                bool otherCollapsed = collapsedGroups?.Contains("other") == true;
                plain.Add(FileItem.GroupHeader(Loc.T("Other"), "other", rest.Count, otherCollapsed));
                if (!otherCollapsed) plain.AddRange(rest);
            }
            return plain;
        }

        var result = new List<FileItem>(sorted.Count + 10);
        if (recent != null)
        {
            bool recentCollapsed = collapsedGroups?.Contains("recent") == true;
            result.Add(FileItem.GroupHeader(RecentAddedTitle(), "recent", recent.Count, recentCollapsed));
            if (!recentCollapsed) result.AddRange(recent);
        }
        if (rest.Count == 0) return result;

        string mode = groupBy == "sort" ? sortBy switch
        {
            "date" => "modified",
            "size" => "size",
            "type" => "type",
            _ => "name",
        } : groupBy;

        var buckets = new List<Bucket>();
        var index = new Dictionary<string, Bucket>(StringComparer.Ordinal);
        foreach (var f in rest)
        {
            var (title, order) = Key(f, mode);
            if (!index.TryGetValue(title, out var bucket))
            {
                bucket = new Bucket(title, order);
                index[title] = bucket;
                buckets.Add(bucket);
            }
            bucket.Items.Add(f);
        }

        bool flip = mode switch
        {
            "name" => sortBy == "name" && sortDesc,
            "size" => sortBy == "size" && sortDesc,
            "type" => sortBy == "type" && sortDesc,
            "modified" or "created" or "accessed" => !(sortBy == "date" && !sortDesc),
            _ => sortDesc,
        };
        IEnumerable<Bucket> ordered = flip
            ? buckets.OrderByDescending(b => b.Order).ThenByDescending(b => b.Title, StringComparer.CurrentCultureIgnoreCase)
            : buckets.OrderBy(b => b.Order).ThenBy(b => b.Title, StringComparer.CurrentCultureIgnoreCase);
        // Dolphin's "Ordner zuerst": with grouping on, the folders group stays at the top in both directions.
        if (AppSettings.Current.FoldersFirst)
            ordered = ordered.OrderBy(b => b.Items.Count > 0 && b.Items.All(i => i.IsDir) ? 0 : 1);

        foreach (var b in ordered)
        {
            string gKey = $"{mode}:{b.Title}";
            bool collapsed = collapsedGroups?.Contains(gKey) == true;
            result.Add(FileItem.GroupHeader(Loc.T(b.Title), gKey, b.Items.Count, collapsed));
            if (!collapsed) result.AddRange(b.Items);
        }
        return result;
    }

    static (string title, long order) Key(FileItem f, string mode) => mode switch
    {
        "size" => SizeKey(f),
        "modified" => DateKey(Stamp(f, "modified")),
        "created" => DateKey(Stamp(f, "created")),
        "accessed" => DateKey(Stamp(f, "accessed")),
        "type" => (string.IsNullOrEmpty(f.TypeName) ? Loc.T("Unknown") : f.TypeName, 0),
        "tags" => TagKey(f),
        _ => NameKey(f),
    };

    static (string, long) NameKey(FileItem f)
    {
        char c = f.Name.Length > 0 ? char.ToUpperInvariant(f.Name[0]) : '#';
        if (char.IsDigit(c)) return ("0–9", 0);
        if (c is >= 'A' and <= 'Z') return (c.ToString(), c);
        return ("#", 1);
    }

    static (string, long) SizeKey(FileItem f)
    {
        if (f.IsDir) return (Loc.T("Folders"), 0);
        long n = f.Size;
        if (n <= 0) return (Loc.T("Empty"), 1);
        if (n < 16 * 1024) return (Loc.T("Under 16 KB"), 2);
        if (n < 1024 * 1024) return (Loc.T("Under 1 MB"), 3);
        if (n < 128L * 1024 * 1024) return (Loc.T("Under 128 MB"), 4);
        return (Loc.T("128 MB and larger"), 5);
    }

    static (string, long) TagKey(FileItem f)
    {
        if (!f.HasTags) return (Loc.T("No tags"), 1);
        string title = string.Join(", ", f.Tags);
        return (title, 0);
    }

    static DateTime Stamp(FileItem f, string which)
    {
        if (which == "modified" || f.IsRemote || string.IsNullOrEmpty(f.FullPath) || f.FullPath[0] == '\0')
            return f.Modified;
        try
        {
            FileSystemInfo info = f.IsDir ? new DirectoryInfo(f.FullPath) : new FileInfo(f.FullPath);
            return which == "created" ? info.CreationTime : info.LastAccessTime;
        }
        catch { return DateTime.MinValue; }
    }

    static (string, long) DateKey(DateTime when)
    {
        if (when.Year < 1970) return (Loc.T("Unknown"), 0);
        var today = DateTime.Today;
        var day = when.Date;
        if (day == today) return (Loc.T("Today"), day.Ticks);
        if (day == today.AddDays(-1)) return (Loc.T("Yesterday"), day.Ticks);
        int delta = ((int)day.DayOfWeek - (int)CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek + 7) % 7;
        var weekStart = day.AddDays(-delta);
        var thisWeek = today.AddDays(-(((int)today.DayOfWeek - (int)CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek + 7) % 7));
        if (weekStart == thisWeek) return (Loc.T("This week"), weekStart.Ticks);
        if (weekStart == thisWeek.AddDays(-7)) return (Loc.T("Last week"), weekStart.Ticks);
        if (day.Year == today.Year && day.Month == today.Month) return (Loc.T("This month"), new DateTime(day.Year, day.Month, 1).Ticks);
        if (day.Year == today.AddMonths(-1).Year && day.Month == today.AddMonths(-1).Month)
            return (Loc.T("Last month"), new DateTime(day.Year, day.Month, 1).Ticks);
        var month = new DateTime(day.Year, day.Month, 1);
        return (month.ToString("MMMM yyyy", CultureInfo.CurrentCulture), month.Ticks);
    }

    sealed class Bucket
    {
        public Bucket(string title, long order) { Title = title; Order = order; }
        public string Title { get; }
        public long Order { get; }
        public List<FileItem> Items { get; } = new();
    }
}
