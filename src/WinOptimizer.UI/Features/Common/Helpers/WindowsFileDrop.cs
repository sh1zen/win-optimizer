using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Xaml;
using Windows.Foundation;
using WinRT.Interop;

namespace WinOptimizer.UI.Features.Common.Helpers;

/// <summary>Receives Explorer paths on a single drop area when the app is elevated.</summary>
internal sealed class WindowsFileDrop : IDisposable
{
    private const uint DropFiles = 0x0233;
    private const uint CopyGlobalData = 0x0049;
    private const uint AllowMessage = 1;
    private readonly nint _owner;
    private readonly FrameworkElement _target;
    private readonly Action<IReadOnlyList<string>> _dropped;
    private readonly SubclassProcedure _procedure;
    private readonly List<nint> _windows = [];

    public WindowsFileDrop(Window owner, FrameworkElement target, Action<IReadOnlyList<string>> dropped)
    {
        _owner = WindowNative.GetWindowHandle(owner);
        _target = target;
        _dropped = dropped;
        _procedure = Receive;
        Register(_owner);
        EnumChildWindows(_owner, (window, _) => { Register(window); return true; }, 0);
    }

    private void Register(nint window)
    {
        if (!SetWindowSubclass(window, _procedure, 1, 0)) return;
        // Explorer transfers the HDROP handle before delivering WM_DROPFILES.
        if (!ChangeWindowMessageFilterEx(window, CopyGlobalData, AllowMessage, 0) ||
            !ChangeWindowMessageFilterEx(window, DropFiles, AllowMessage, 0))
        {
            Unregister(window);
            return;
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
            if (!_target.IsLoaded || _target.XamlRoot is not { } root || !DragQueryPoint(drop, out var point)) return 0;
            MapWindowPoints(window, _owner, ref point, 1);
            var origin = new Point(point.X / root.RasterizationScale, point.Y / root.RasterizationScale);
            if (_target.TransformToVisual(null).Inverse is not { } inverse ||
                !inverse.TryTransform(origin, out var local) ||
                !new Rect(0, 0, _target.ActualWidth, _target.ActualHeight).Contains(local)) return 0;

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
        ChangeWindowMessageFilterEx(window, DropFiles, 0, 0);
        ChangeWindowMessageFilterEx(window, CopyGlobalData, 0, 0);
        RemoveWindowSubclass(window, _procedure, 1);
    }

    public void Dispose()
    {
        foreach (var window in _windows) Unregister(window);
        _windows.Clear();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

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

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeWindowMessageFilterEx(nint window, uint message, uint action, nint status);

    [DllImport("user32.dll")]
    private static extern int MapWindowPoints(nint from, nint to, ref NativePoint point, uint count);

    [DllImport("shell32.dll")]
    private static extern void DragAcceptFiles(nint window, [MarshalAs(UnmanagedType.Bool)] bool accept);

    [DllImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DragQueryPoint(nint drop, out NativePoint point);

    [DllImport("shell32.dll", EntryPoint = "DragQueryFileW", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFile(nint drop, uint index, StringBuilder? path, uint length);

    [DllImport("shell32.dll")]
    private static extern void DragFinish(nint drop);
}
