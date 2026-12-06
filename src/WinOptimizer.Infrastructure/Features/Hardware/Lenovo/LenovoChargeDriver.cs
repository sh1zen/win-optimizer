using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using WinOptimizer.Core.Features.Utilities;

namespace WinOptimizer.Infrastructure.Features.Hardware.Lenovo;

internal enum LenovoChargeEndpoint { PowerManager, EnergyManagement }

internal interface ILenovoChargeDriver
{
    ILenovoChargeSession? Open(LenovoChargeEndpoint endpoint);
}

internal interface ILenovoChargeSession : IDisposable
{
    uint Send(uint controlCode, uint request);
}

internal sealed class LenovoChargeDriver : ILenovoChargeDriver
{
    public ILenovoChargeSession? Open(LenovoChargeEndpoint endpoint)
    {
        var (path, access) = endpoint switch
        {
            LenovoChargeEndpoint.PowerManager => (@"\\.\IBMPmDrv", 1u), // FILE_READ_DATA
            LenovoChargeEndpoint.EnergyManagement => (@"\\.\EnergyDrv", 3u), // FILE_READ_DATA | FILE_WRITE_DATA
            _ => throw new ArgumentOutOfRangeException(nameof(endpoint))
        };
        var handle = CreateFile(path, access, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
        if (!handle.IsInvalid) return new Session(handle);

        var error = Marshal.GetLastWin32Error();
        handle.Dispose();
        if (error is 2 or 3) return null;
        throw new Win32Exception(error, "Windows could not open the Lenovo battery driver. Check the installed driver and application permissions.");
    }

    private sealed class Session(SafeFileHandle handle) : ILenovoChargeSession
    {
        public uint Send(uint controlCode, uint request)
        {
            const uint bufferSize = sizeof(uint);
            if (!DeviceIoControl(handle, controlCode, in request, bufferSize, out var result, bufferSize, out var count, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "The Lenovo battery driver request failed. Check the driver for this model.");
            if (count != bufferSize)
                throw new UtilityOperationException("The Lenovo battery driver returned an incomplete response. Check the driver for this model.");
            return result;
        }

        public void Dispose() => handle.Dispose();
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, in uint input, uint inputLength,
        out uint output, uint outputLength, out uint returned, IntPtr overlapped);
}
