using Microsoft.Win32.SafeHandles;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using WinOptimizer.Core.Features.Utilities;

namespace WinOptimizer.Infrastructure.Features.Hardware.Framework;

internal interface IFrameworkChargeDevice
{
    (byte Minimum, byte Maximum)? ReadLimits();
    void SetLimits(byte minimum, byte maximum);
}

internal sealed class FrameworkBatteryFirmware(IFrameworkChargeDevice device) : IBatteryFirmwareProvider
{
    internal static BatteryManufacturerRule Support { get; } = new(BatteryManufacturer.Framework, name => name is "FRAMEWORK" or "FRAMEWORK COMPUTER INC.", new(
        "Framework BIOS and driver bundle", new("https://frame.work/support"),
        new("https://guides.frame.work/Guide/Enabling%2BBattery%2BSaver%2BFunctionality%2Bin%2BBIOS/392"), BatterySupportSetupKind.DriverAndUtility));

    private const string Provider = "Framework Battery Charge Limit";
    private const int Limited = 80;
    private const int Full = 100;

    public BatteryManufacturer Manufacturer => BatteryManufacturer.Framework;

    public FirmwareChargeState Read()
    {
        try
        {
            var limits = ReadLimits();
            if (limits == null) return new(Provider, [], null, BatteryControlIssue.FirmwareUnsupported);
            var (minimum, maximum) = limits.Value;
            return new(Provider, minimum <= Limited ? [Limited, Full] : [Full], maximum);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3)
        {
            return new(Provider, [], null, BatteryControlIssue.InterfaceUnavailable);
        }
    }

    public void SetLimit(int percentage, int? resumeThreshold = null)
    {
        if (percentage is not (Limited or Full)) throw new ArgumentOutOfRangeException(nameof(percentage));
        if (resumeThreshold.HasValue) throw new ArgumentOutOfRangeException(nameof(resumeThreshold));

        var current = ReadLimits();
        if (current == null || current.Value.Minimum > percentage)
            throw new UtilityOperationException("Framework firmware cannot set this limit with the current minimum. Check the battery settings in UEFI.");
        if (current.Value.Maximum == percentage) return;

        device.SetLimits(current.Value.Minimum, (byte)percentage);
        if (ReadLimits() != (current.Value.Minimum, (byte)percentage))
            throw new UtilityOperationException("Framework firmware did not confirm both charging limits.");
    }

    private (byte Minimum, byte Maximum)? ReadLimits()
    {
        var result = device.ReadLimits();
        if (result is { } limits && (limits.Maximum is 0 or > Full || limits.Minimum > limits.Maximum))
            throw new UtilityOperationException("Framework firmware returned invalid battery charging limits. Check the installed BIOS and driver.");
        return result;
    }
}

internal sealed class FrameworkChargeDevice : IFrameworkChargeDevice
{
    // CTL_CODE(FILE_DEVICE_CROS_EMBEDDED_CONTROLLER, 0x801, METHOD_BUFFERED, FILE_READ_DATA | FILE_WRITE_DATA)
    private const uint ExecuteCommand = (0x80ecu << 16) | (3u << 14) | (0x801u << 2);
    private const uint ChargeLimitCommand = 0x3e03;
    private const byte GetLimits = 0x08;
    private const byte SetLimitsCommand = 0x02;
    private const uint InvalidCommand = 1;
    private const int HeaderSize = 20;
    private const int MaximumResponse = 0x100 - 8;

    public (byte Minimum, byte Maximum)? ReadLimits()
    {
        var (status, response) = Send(GetLimits, 0xff, 0xff);
        if (status == InvalidCommand) return null;
        CheckStatus(status);
        if (response.Length != 2)
            throw new UtilityOperationException("The Framework driver returned an invalid charging response.");
        return (response.Span[1], response.Span[0]);
    }

    public void SetLimits(byte minimum, byte maximum)
    {
        var (status, response) = Send(SetLimitsCommand, maximum, minimum);
        CheckStatus(status);
        if (response.Length != 0)
            throw new UtilityOperationException("The Framework driver returned an invalid charging acknowledgement.");
    }

    private static (uint Status, ReadOnlyMemory<byte> Response) Send(byte action, byte maximum, byte minimum)
    {
        using var handle = CreateFile(@"\\.\GLOBALROOT\Device\CrosEC", 0xc0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not open the Framework EC driver. Check the installed driver and application permissions.");

        var request = new byte[HeaderSize + MaximumResponse];
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(4), ChargeLimitCommand);
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(8), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(12), MaximumResponse);
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(16), 0xff);
        request[HeaderSize] = action;
        request[HeaderSize + 1] = maximum;
        request[HeaderSize + 2] = minimum;

        var response = new byte[request.Length];
        if (!DeviceIoControl(handle, ExecuteCommand, request, (uint)request.Length, response, (uint)response.Length, out var count, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "The Framework battery driver request failed. Check the driver for this model.");
        if (count < HeaderSize || count > response.Length)
            throw new UtilityOperationException("The Framework driver returned an incomplete charging response.");
        return (BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(16)), response.AsMemory(HeaderSize, (int)count - HeaderSize));
    }

    private static void CheckStatus(uint status)
    {
        if (status != 0)
            throw new UtilityOperationException($"Framework firmware rejected the battery request (code {status}). Check the BIOS and driver for this model.");
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, uint inputLength,
        [Out] byte[] output, uint outputLength, out uint returned, IntPtr overlapped);
}
