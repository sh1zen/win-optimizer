using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace WinOptimizer.UI.Features.Common.Helpers;

/// <summary>Receives Explorer paths on a single drop area when the app is elevated.</summary>
internal sealed class WindowsFileDrop : IDisposable
{
    private const uint DropFiles = 0x0233;
    private const uint CopyGlobalData = 0x0049;
    private const uint CopyData = 0x004A;
    private const uint AllowMessage = 1;
    private const uint ResetMessage = 0;
    private const int AccessDenied = 5;
    private static readonly uint[] ShellDropMessages = [CopyGlobalData, CopyData, DropFiles];
    private readonly FrameworkElement _target;
    private readonly Action<IReadOnlyList<string>> _dropped;
    private readonly SubclassProcedure _procedure;
    private readonly List<nint> _windows = [];

    public WindowsFileDrop(FrameworkElement target, Action<IReadOnlyList<string>> dropped)
    {
        _target = target;
        _dropped = dropped;
        _procedure = Receive;
        if (target.XamlRoot?.ContentIslandEnvironment is not { } environment) return;
        var owner = Win32Interop.GetWindowFromWindowId(environment.AppWindowId);
        if (owner == 0) return;
        Register(owner);
        EnumChildWindows(owner, (window, _) => { Register(window); return true; }, 0);
    }

    private void Register(nint window)
    {
        if (!SetWindowSubclass(window, _procedure, 1, 0)) return;
        // Explorer transfers drop data before delivering WM_DROPFILES.
        // A low-integrity process can accept local drops but cannot change the message filter.
        foreach (var message in ShellDropMessages)
        {
            if (!ChangeWindowMessageFilterEx(window, message, AllowMessage, 0) &&
                Marshal.GetLastPInvokeError() != AccessDenied)
            {
                Unregister(window);
                return;
            }
        }
        DragAcceptFiles(window, true);
        _windows.Add(window);
    }

    private nint Receive(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message != DropFiles) return DefSubclassProc(window, message, wParam, lParam);
        var drop = (nint)wParam;
        try
        {
            if (!_target.IsLoaded || _target.XamlRoot?.CoordinateConverter is not { } coordinates) return 0;
            // A nonclient DROPFILES point is already in screen coordinates.
            if (DragQueryPoint(drop, out var point) && !ClientToScreen(window, ref point)) return 0;
            var localPoint = coordinates.ConvertScreenToLocal(point);
            if (!VisualTreeHelper.FindElementsInHostCoordinates(localPoint, _target).Any()) return 0;

            var count = DragQueryFile(drop, uint.MaxValue, null, 0);
            var paths = new List<string>();
            for (uint index = 0; index < count; index++)
            {
                var length = DragQueryFile(drop, index, null, 0);
                if (length is 0 or >= 32_767) continue;
                var path = new StringBuilder((int)length + 1);
                if (DragQueryFile(drop, index, path, length + 1) == length) paths.Add(path.ToString());
            }
            if (paths.Count != 0)
                _target.DispatcherQueue.TryEnqueue(() => { if (_windows.Count != 0 && _target.IsLoaded) _dropped(paths); });
            return 0;
        }
        finally { DragFinish(drop); }
    }

    private void Unregister(nint window)
    {
        DragAcceptFiles(window, false);
        foreach (var message in ShellDropMessages) ChangeWindowMessageFilterEx(window, message, ResetMessage, 0);
        RemoveWindowSubclass(window, _procedure, 1);
    }

    public void Dispose()
    {
        foreach (var window in _windows) Unregister(window);
        _windows.Clear();
    }

    private delegate nint SubclassProcedure(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    private delegate bool EnumWindowProcedure(nint window, nint parameter);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint window, SubclassProcedure callback, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint window, SubclassProcedure callback, nuint id);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(nint window, EnumWindowProcedure callback, nint parameter);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeWindowMessageFilterEx(nint window, uint message, uint action, nint status);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint window, ref PointInt32 point);

    [DllImport("shell32.dll")]
    private static extern void DragAcceptFiles(nint window, [MarshalAs(UnmanagedType.Bool)] bool accept);

    [DllImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DragQueryPoint(nint drop, out PointInt32 point);

    [DllImport("shell32.dll", EntryPoint = "DragQueryFileW", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFile(nint drop, uint index, StringBuilder? path, uint length);

    [DllImport("shell32.dll")]
    private static extern void DragFinish(nint drop);
}
