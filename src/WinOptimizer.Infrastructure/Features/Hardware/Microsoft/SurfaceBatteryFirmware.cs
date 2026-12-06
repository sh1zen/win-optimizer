using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using WinOptimizer.Core.Features.Utilities;

namespace WinOptimizer.Infrastructure.Features.Hardware.Microsoft;

internal interface ISurfaceChargeDevice
{
    string? FindPath();
    ReadOnlyMemory<byte> Send(string path, byte[] request);
}

/// <summary>Uses the Surface battery driver's fixed charging mode when the firmware advertises it.</summary>
internal sealed class SurfaceBatteryFirmware(ISurfaceChargeDevice device) : IBatteryFirmwareProvider
{
    internal static BatteryManufacturerRule Support { get; } = new(BatteryManufacturer.Surface, name => name.Contains("MICROSOFT"), new(
        "Surface app", new("https://support.microsoft.com/en-us/surface/battery/smart-charging-on-surface"),
        new("https://support.microsoft.com/en-us/surface/battery/smart-charging-on-surface"), BatterySupportSetupKind.OemUtility),
        DirectMatch: name => name.Equals("Microsoft Corporation", StringComparison.OrdinalIgnoreCase) || name.Equals("Microsoft", StringComparison.OrdinalIgnoreCase),
        SetupModel: model => model.Contains("Surface", StringComparison.OrdinalIgnoreCase));

    private const string Provider = "Surface Smart Charging";
    private const byte SetChargeMode = 15;
    private const byte GetChargeMode = 16;
    private const byte FixedMode = 1;
    private const byte FixedLimit = 80;

    public BatteryManufacturer Manufacturer => BatteryManufacturer.Surface;

    public FirmwareChargeState Read()
    {
        try
        {
            var path = device.FindPath();
            if (path == null) return new(Provider, [], null, BatteryControlIssue.InterfaceUnavailable);
            var (supportsFixedMode, limit) = ReadMode(path);
            return supportsFixedMode ? new(Provider, [FixedLimit], limit) :
                new(Provider, [], null, BatteryControlIssue.FirmwareUnsupported);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 1 or 50)
        {
            return new(Provider, [], null, BatteryControlIssue.FirmwareUnsupported);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3 or 1167)
        {
            return new(Provider, [], null, BatteryControlIssue.InterfaceUnavailable);
        }
    }

    public void SetLimit(int percentage, int? resumeThreshold = null)
    {
        if (percentage != FixedLimit) throw new ArgumentOutOfRangeException(nameof(percentage));
        if (resumeThreshold.HasValue) throw new ArgumentOutOfRangeException(nameof(resumeThreshold));

        var path = device.FindPath() ?? throw new UtilityOperationException("The Surface battery driver is unavailable. Check Surface driver updates.");
        var (supportsFixedMode, limit) = ReadMode(path);
        if (!supportsFixedMode) throw new UtilityOperationException("Surface firmware no longer reports a fixed charge mode.");
        if (limit == percentage) return;

        // The fixed-mode payload contains a mode byte and 24 settings bytes.
        var request = new byte[30];
        request[0] = (byte)request.Length;
        request[1] = 3;
        request[3] = SetChargeMode;
        request[5] = FixedMode;
        request[6] = FixedLimit;
        var response = device.Send(path, request).Span;
        if (response.IsEmpty)
            throw new UtilityOperationException("Surface firmware returned no charge-mode status. Reopen Battery charge limit to check the current setting.");
        if (response[0] != 0)
            throw new UtilityOperationException($"Surface firmware rejected the fixed charge limit (code {response[0]}). Check Surface firmware updates.");
    }

    private (bool SupportsFixedMode, int? Limit) ReadMode(string path)
    {
        var response = device.Send(path, [5, 3, 0, GetChargeMode, 0]).Span;
        if (response.Length < 7)
            throw new UtilityOperationException("The Surface battery driver returned an incomplete charge-mode response.");

        var supportedModes = BinaryPrimitives.ReadUInt32LittleEndian(response);
        if ((supportedModes & (1u << FixedMode)) == 0) return (false, null);
        return response[4] switch
        {
            FixedMode when response[6] is >= 50 and <= FixedLimit => (true, response[6]),
            0 or 2 => (true, null),
            _ => throw new UtilityOperationException("Surface firmware returned an unrecognized charge mode or limit. Check Surface firmware updates.")
        };
    }
}

internal sealed class SurfaceChargeDevice : ISurfaceChargeDevice
{
    private static readonly Guid BatteryClientInterface = new("31076642-1572-4FBB-A5DD-4B879B515476");
    private static readonly Guid IntegrationDeviceInterface = new("54F596C1-3B0D-40F2-97A4-FCBCFD253D3B");
    private const uint ExecuteBatteryCommand = 0x00225C00;
    private const uint PresentInterfaces = 0;
    private const uint ConfigBufferSmall = 0x1A;

    public string? FindPath() => FindPath(BatteryClientInterface) ?? FindPath(IntegrationDeviceInterface);

    public ReadOnlyMemory<byte> Send(string path, byte[] request)
    {
        using var handle = CreateFile(path, 0xc0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not open the Surface battery driver. Check the installed driver and application permissions.");
        var response = new byte[512];
        if (!DeviceIoControl(handle, ExecuteBatteryCommand, request, (uint)request.Length,
            response, (uint)response.Length, out var count, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "The Surface battery driver request failed. Check Surface driver updates and application permissions.");
        if (count > response.Length) throw new UtilityOperationException("The Surface battery driver returned an invalid response length.");
        return response.AsMemory(0, (int)count);
    }

    private static string? FindPath(Guid interfaceClass)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var status = CM_Get_Device_Interface_List_SizeW(out var size, in interfaceClass, null, PresentInterfaces);
            CheckEnumeration(status);
            if (size <= 1) return null;

            var buffer = new char[size];
            status = CM_Get_Device_Interface_ListW(in interfaceClass, null, buffer, size, PresentInterfaces);
            if (status == ConfigBufferSmall) continue;
            CheckEnumeration(status);
            var paths = new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
            return paths switch
            {
                [] => null,
                [var path] => path,
                _ => throw new UtilityOperationException("Multiple Surface battery interfaces are active. A unique endpoint could not be selected.")
            };
        }
        throw new UtilityOperationException("The Surface battery interfaces changed during discovery. Reopen Battery charge limit to retry.");
    }

    private static void CheckEnumeration(uint status)
    {
        if (status != 0)
            throw new Win32Exception((int)CM_MapCrToWin32Err(status, 31), $"Windows could not enumerate the Surface battery interface (code 0x{status:X}).");
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_Interface_List_SizeW(out uint size, in Guid interfaceClass, string? instance, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_Interface_ListW(in Guid interfaceClass, string? instance, [Out] char[] buffer, uint size, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_MapCrToWin32Err(uint status, uint defaultError);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, uint inputLength,
        [Out] byte[] output, uint outputLength, out uint returned, IntPtr overlapped);
}
