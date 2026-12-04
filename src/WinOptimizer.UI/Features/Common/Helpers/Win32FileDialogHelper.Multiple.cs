using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using WinRT.Interop;
using Native = Windows.Win32.UI.Shell;

namespace WinOptimizer.UI.Features.Common.Helpers;

public static partial class Win32FileDialogHelper
{
    private const int DialogCancelled = unchecked((int)0x800704C7);
    private const uint SelectFoldersControl = 1;

    public static IReadOnlyList<string> ShowFilesOrFoldersPicker(Window window, string title, string selectFoldersLabel)
    {
        var owner = WindowNative.GetWindowHandle(window);
        var files = CreatePicker(title, FOS.FOS_FILEMUSTEXIST);
        var events = new FolderPickerSwitch(files);
        var sink = Marshal.GetComInterfaceForObject(events, typeof(IFileDialogEvents));
        try
        {
            ((IFileDialogCustomize)files).AddPushButton(SelectFoldersControl, selectFoldersLabel);
            files.Advise(sink, out var cookie);
            try
            {
                var result = files.Show(owner);
                if (!events.SelectFolders) return ReadPaths(files, result);
            }
            finally { files.Unadvise(cookie); }

            var folders = CreatePicker(selectFoldersLabel, FOS.FOS_PICKFOLDERS);
            try
            {
                if (events.InitialFolder is { } folder) folders.SetFolder(folder);
                return ReadPaths(folders, folders.Show(owner));
            }
            finally { Marshal.ReleaseComObject(folders); }
        }
        finally
        {
            Marshal.Release(sink);
            if (events.InitialFolder is { } folder) Marshal.ReleaseComObject(folder);
            Marshal.ReleaseComObject(files);
        }
    }

    private static IFileDialog CreatePicker(string title, FOS mode)
    {
        var dialog = (IFileDialog)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_FileOpenDialog)!)!;
        try
        {
            dialog.SetOptions(FOS.FOS_FORCEFILESYSTEM | FOS.FOS_PATHMUSTEXIST | FOS.FOS_ALLOWMULTISELECT | mode);
            dialog.SetTitle(title);
            return dialog;
        }
        catch
        {
            Marshal.ReleaseComObject(dialog);
            throw;
        }
    }

    private static IReadOnlyList<string> ReadPaths(IFileDialog dialog, int result)
    {
        if (result == DialogCancelled) return [];
        Marshal.ThrowExceptionForHR(result);
        ((Native.IFileOpenDialog)dialog).GetResults(out var items);
        try
        {
            items.GetCount(out var count);
            var paths = new List<string>();
            for (uint index = 0; index < count; index++)
            {
                items.GetItemAt(index, out var item);
                try
                {
                    ((IShellItem)item).GetDisplayName(SIGDN.SIGDN_FILESYSPATH, out var path);
                    paths.Add(path);
                }
                finally { Marshal.ReleaseComObject(item); }
            }
            return paths;
        }
        finally { Marshal.ReleaseComObject(items); }
    }

    [ComImport, Guid("e6fdd21a-163f-4975-9c8c-a69f1ba37034"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialogCustomize
    {
        void EnableOpenDropDown(uint id);
        void AddMenu(uint id, [MarshalAs(UnmanagedType.LPWStr)] string label);
        void AddPushButton(uint id, [MarshalAs(UnmanagedType.LPWStr)] string label);
    }

    [ComVisible(true), Guid("973510db-7d7f-452b-8975-74a85828d354"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileDialogEvents
    {
        [PreserveSig] int OnFileOk(nint dialog);
        [PreserveSig] int OnFolderChanging(nint dialog, nint folder);
        [PreserveSig] int OnFolderChange(nint dialog);
        [PreserveSig] int OnSelectionChange(nint dialog);
        [PreserveSig] int OnShareViolation(nint dialog, nint item, out uint response);
        [PreserveSig] int OnTypeChange(nint dialog);
        [PreserveSig] int OnOverwrite(nint dialog, nint item, out uint response);
    }

    [ComVisible(true), Guid("36116642-d713-4b97-9b83-7484a9d00433"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileDialogControlEvents
    {
        [PreserveSig] int OnItemSelected(nint customize, uint control, uint item);
        [PreserveSig] int OnButtonClicked(nint customize, uint control);
        [PreserveSig] int OnCheckButtonToggled(nint customize, uint control, [MarshalAs(UnmanagedType.Bool)] bool isChecked);
        [PreserveSig] int OnControlActivating(nint customize, uint control);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class FolderPickerSwitch(IFileDialog dialog) : IFileDialogEvents, IFileDialogControlEvents
    {
        public bool SelectFolders { get; private set; }
        public IShellItem? InitialFolder { get; private set; }

        public int OnButtonClicked(nint customize, uint control)
        {
            if (control != SelectFoldersControl) return 0;
            try
            {
                dialog.GetFolder(out var folder);
                InitialFolder = folder;
                SelectFolders = true;
                dialog.Close(DialogCancelled);
                return 0;
            }
            catch (COMException error) { return error.HResult; }
        }

        public int OnFileOk(nint dialog) => 0;
        public int OnFolderChanging(nint dialog, nint folder) => 0;
        public int OnFolderChange(nint dialog) => 0;
        public int OnSelectionChange(nint dialog) => 0;
        public int OnShareViolation(nint dialog, nint item, out uint response) { response = 0; return 0; }
        public int OnTypeChange(nint dialog) => 0;
        public int OnOverwrite(nint dialog, nint item, out uint response) { response = 0; return 0; }
        public int OnItemSelected(nint customize, uint control, uint item) => 0;
        public int OnCheckButtonToggled(nint customize, uint control, bool isChecked) => 0;
        public int OnControlActivating(nint customize, uint control) => 0;
    }
}
