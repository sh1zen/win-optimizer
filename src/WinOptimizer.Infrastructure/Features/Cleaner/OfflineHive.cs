using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace WinOptimizer.Infrastructure.Features.Cleaner;

/// <summary>Reads private copies without mounting them or applying the caller's permissions to their keys.</summary>
internal static class OfflineHive
{
    internal static void Verify(string source, string destination, CancellationToken ct, bool export)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            Check(OROpenHive(source, out var input));
            try
            {
                if (export) Check(ORSaveHive(input, destination, 10, 0));
                Check(OROpenHive(destination, out var output));
                try { Compare(input, output, ct, 0); }
                finally { Check(ORCloseHive(output)); }
            }
            finally { Check(ORCloseHive(input)); }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        { throw new IOException("Windows offline registry support is unavailable. The original hive was preserved.", ex); }
    }

    private static void Compare(nint left, nint right, CancellationToken ct, int depth)
    {
        ct.ThrowIfCancellationRequested();
        if (depth > 512) throw new IOException("Registry nesting exceeds the supported depth.");
        var info = Inspect(left);
        if (info != Inspect(right) || !Security(left).AsSpan().SequenceEqual(Security(right)))
            throw new IOException("Registry key metadata or permissions changed during export.");

        var names = new StringBuilder(checked(info.MaxValueName + 1));
        var data = new byte[info.MaxValueSize];
        var actual = new byte[data.Length];
        for (int i = 0; i < info.Values; i++)
        {
            ct.ThrowIfCancellationRequested();
            int length = names.Capacity, bytes = data.Length, otherBytes = actual.Length;
            Check(OREnumValue(left, i, names, ref length, out var type, data, ref bytes));
            Check(ORGetValue(right, null, names.ToString(), out var actualType, actual, ref otherBytes));
            if (type != actualType || bytes != otherBytes || !data.AsSpan(0, bytes).SequenceEqual(actual.AsSpan(0, otherBytes)))
                throw new IOException("Registry data changed during export.");
        }

        names = new StringBuilder(checked(info.MaxName + 1));
        for (int i = 0; i < info.Children; i++)
        {
            ct.ThrowIfCancellationRequested();
            int length = names.Capacity;
            Check(OREnumKey(left, i, names, ref length, 0, 0, 0));
            string name = names.ToString();
            Check(OROpenKey(left, name, out var a));
            try
            {
                Check(OROpenKey(right, name, out var b));
                try { Compare(a, b, ct, depth + 1); }
                finally { Check(ORCloseKey(b)); }
            }
            finally { Check(ORCloseKey(a)); }
        }
    }

    private sealed record KeyInfo(int Children, int MaxName, int Values, int MaxValueName, int MaxValueSize, string Class, uint Flags);

    private static KeyInfo Inspect(nint key)
    {
        var label = new StringBuilder(256);
        int size = label.Capacity;
        Check(ORQueryInfoKey(key, label, ref size, out var children, out var maxName, out _, out var values,
            out var maxValueName, out var maxValueSize, out _, 0));
        if (children < 0 || values < 0 || maxName is < 0 or > 16384 || maxValueName is < 0 or > 16384 ||
            maxValueSize is < 0 or > 67108864)
            throw new IOException("Registry metadata exceeds the verification limits.");
        Check(ORGetVirtualFlags(key, out var flags));
        return new(children, maxName, values, maxValueName, maxValueSize, label.ToString(), flags);
    }

    private static byte[] Security(nint key)
    {
        const uint ownerGroupDaclSacl = 15;
        int length = 0;
        var status = ORGetKeySecurity(key, ownerGroupDaclSacl, null, ref length);
        if (status is not (122 or 234)) Check(status);
        if (length is <= 0 or > 1048576) throw new IOException("Invalid registry security descriptor length.");
        var buffer = new byte[length];
        Check(ORGetKeySecurity(key, ownerGroupDaclSacl, buffer, ref length));
        return buffer;
    }

    private static void Check(int status)
    {
        if (status != 0) throw new Win32Exception(status, $"Offline registry: {new Win32Exception(status).Message} ({status})");
    }

    private const string Library = "offreg.dll";
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int OROpenHive(string path, out nint root);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int ORCloseHive(nint root);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int ORSaveHive(nint root, string path, int major, int minor);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int OROpenKey(nint key, string name, out nint child);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int ORCloseKey(nint key);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int ORGetKeySecurity(nint key, uint mask, [Out] byte[]? data, ref int length);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int ORGetVirtualFlags(nint key, out uint flags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int OREnumKey(nint key, int index, StringBuilder name, ref int length, nint label, nint size, nint time);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int OREnumValue(nint key, int index, StringBuilder name, ref int length, out uint type, [Out] byte[] data, ref int size);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int ORGetValue(nint key, string? path, string name, out uint type, [Out] byte[] data, ref int length);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int ORQueryInfoKey(nint key, StringBuilder? label, ref int length, out int children, out int maxName,
        out int maxClass, out int values, out int maxValueName, out int maxValueSize, out int security, nint time);
}
