using System.IO.Enumeration;
using WinOptimizer.Core.Features.Disks;

namespace WinOptimizer.UI.Features.Disks;

/// <summary>Indexes the paths and extensions of a completed recovery scan.</summary>
internal sealed class RecoveryBrowser
{
    private readonly DiskRecoveryItem[] _files;
    private readonly Dictionary<string, DiskRecoveryItem[]> _filesByFolder;
    private readonly Dictionary<string, string[]> _foldersByParent;
    private readonly DiskRecoveryItem[] _unknown;

    public DiskRecoveryScan Scan { get; }
    public string? DesktopFolder { get; }
    public string[] Extensions { get; }
    public bool HasUnknown => _unknown.Length != 0;

    public RecoveryBrowser(DiskRecoveryScan scan, CancellationToken ct)
    {
        Scan = scan;
        var comparer = StringComparer.OrdinalIgnoreCase;
        _files = scan.Files.OrderBy(file => file.Name, comparer).ThenBy(file => file.Folder, comparer).ToArray();
        _unknown = _files.Where(file => file.Folder is null).ToArray();
        _filesByFolder = _files.Where(file => file.Folder is not null).GroupBy(file => file.Folder!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        var allFolders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var folder in _filesByFolder.Keys)
        {
            ct.ThrowIfCancellationRequested();
            AddAncestors(folder);
        }
        if (scan.DesktopFolder is { Length: > 0 } desktop)
        {
            DesktopFolder = allFolders.TryGetValue(desktop, out var exact) ? exact :
                allFolders.FirstOrDefault(folder => string.Equals(folder, desktop, StringComparison.OrdinalIgnoreCase)) ?? desktop;
            AddAncestors(DesktopFolder);
        }
        _foldersByParent = allFolders.GroupBy(Parent, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.OrderBy(path => path, comparer).ToArray(), StringComparer.Ordinal);
        Extensions = _files.Select(file => file.Extension).Distinct(comparer).Order(comparer).ToArray();
        ct.ThrowIfCancellationRequested();

        void AddAncestors(string folder)
        {
            for (var current = folder; current.Length != 0 && allFolders.Add(current); current = Parent(current)) { }
        }
    }

    public IReadOnlyList<string> Children(string path) => _foldersByParent.GetValueOrDefault(path) ?? [];

    public IReadOnlyList<DiskRecoveryItem> Match(string? folder, bool unknown, string? extension, DiskRecoveryQuality? quality, string query,
        CancellationToken ct)
    {
        query = query.Trim().Replace('/', '\\').TrimStart('\\');
        var wildcard = query.Contains('*') || query.Contains('?');
        var path = query.Contains('\\');
        var expression = wildcard ? query.Replace('\\', '/') : query;
        var prefix = folder is { Length: > 0 } ? folder + "\\" : folder;
        var scope = unknown ? _unknown : folder is null || query.Length != 0 ? _files :
            _filesByFolder.GetValueOrDefault(folder) ?? [];
        if (query.Length == 0 && extension is null && quality is null)
        {
            ct.ThrowIfCancellationRequested();
            return scope;
        }
        var result = new List<DiskRecoveryItem>();
        foreach (var file in scope)
        {
            ct.ThrowIfCancellationRequested();
            if (quality.HasValue && file.Quality != quality) continue;
            if (extension is not null && !string.Equals(file.Extension, extension, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!unknown && prefix is not null && query.Length != 0 &&
                (file.Folder is null || !string.Equals(file.Folder, folder, StringComparison.Ordinal) &&
                    !file.Folder.StartsWith(prefix, StringComparison.Ordinal)))
                continue;
            if (query.Length != 0)
            {
                var name = path && file.Folder is not null ? Path.Join(file.Folder, file.Name) : file.Name;
                var fullName = path ? Path.Join(Scan.Source, name) : name;
                if (wildcard)
                {
                    // This matcher interprets backslash as an escape. Use forward slashes for paths.
                    if (!FileSystemName.MatchesSimpleExpression(expression, name.Replace('\\', '/'), ignoreCase: true) &&
                        !FileSystemName.MatchesSimpleExpression(expression, fullName.Replace('\\', '/'), ignoreCase: true)) continue;
                }
                else if (!fullName.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            }
            result.Add(file);
        }
        return result;
    }

    public static string Parent(string path) => Path.GetDirectoryName(path) ?? "";
}
