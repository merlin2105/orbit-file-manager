using System;
using System.Collections.Generic;
using System.IO;

namespace Orbit;

internal sealed record SearchFilters(HashSet<string> Extensions, long? Minimum, long? Maximum, DateTime? ModifiedSince)
{
    public bool MatchesName(string name, bool directory) =>
        !directory && (Extensions.Count == 0 || Extensions.Contains(Path.GetExtension(name)));

    public bool MatchesMetadata(string path)
    {
        if (Minimum == null && Maximum == null && ModifiedSince == null) return true;
        try
        {
            var file = new FileInfo(path);
            return file.Exists && !(file.Length < Minimum || file.Length > Maximum || file.LastWriteTimeUtc < ModifiedSince);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
