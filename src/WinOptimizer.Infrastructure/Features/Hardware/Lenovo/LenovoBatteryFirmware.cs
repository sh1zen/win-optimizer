using System.ComponentModel;
using WinOptimizer.Core.Features.Utilities;
using WinOptimizer.Infrastructure.Features.Utilities;

namespace WinOptimizer.Infrastructure.Features.Hardware.Lenovo;

internal sealed class LenovoBatteryFirmware(IBatteryWmi wmi, ILenovoChargeDriver driver) : IBatteryFirmwareProvider
{
    internal static BatteryManufacturerRule Support { get; } = new(BatteryManufacturer.Lenovo, name => name.Contains("LENOVO"), new(
        "Lenovo Vantage + Lenovo power/ACPI driver", new("https://pcsupport.lenovo.com/us/en"),
        new("https://support.lenovo.com/us/en/solutions/ht513315"), BatterySupportSetupKind.DriverAndUtility));

    private const string InventoryScope = @"root\cimv2";
    private const string PowerManager = "Lenovo Power Manager";
    private const string ConservationMode = "Lenovo Conservation Mode";
    private const int ChargeLimit = 80;
    private const int FullCharge = 100;
    private const int RestartThreshold = 75;

    private const uint PrimaryBattery = 1;
    private const uint PrimaryBatteryArgument = PrimaryBattery << 8;
    private const uint SetThresholdMode = 0x22261c;
    private const uint GetStartThreshold = 0x22262c;
    private const uint SetStartThreshold = 0x222630;
    private const uint GetStopThreshold = 0x222634;
    private const uint SetStopThreshold = 0x222638;
    private const uint ThresholdEnabled = 1;
    private const uint ThresholdDisabled = 0;
    private const uint ThresholdRejected = 0x80000000;

    private const uint ChargeMode = 0x831020f8;
    private const uint GetChargeMode = 0xff;
    private const uint EnableConservation = 0x03;
    private const uint DisableConservation = 0x05;
    private const uint DisableRapidCharge = 0x08;
    private const uint ConservationFlag = 0x20;
    private const uint RapidChargeFlag = 0x04;
    private const uint NormalChargingFlag = 0x200;

    public BatteryManufacturer Manufacturer => BatteryManufacturer.Lenovo;

    public FirmwareChargeState Read()
    {
        var endpoint = FindEndpoint();
        if (endpoint == null) return new("Lenovo", [], null, BatteryControlIssue.FirmwareUnsupported);

        var provider = endpoint == LenovoChargeEndpoint.PowerManager ? PowerManager : ConservationMode;
        try
        {
            using var session = driver.Open(endpoint.Value);
            if (session == null) return new(provider, [], null, BatteryControlIssue.InterfaceUnavailable);
            if (endpoint == LenovoChargeEndpoint.PowerManager)
            {
                var (start, stop) = ReadThresholds(session);
                return new(provider, [ChargeLimit, FullCharge], stop == 0 ? FullCharge : stop)
                {
                    ActiveResumeThreshold = stop is > 0 and < FullCharge ? start + 1 : null
                };
            }

            var mode = ReadChargeMode(session);
            return new(provider, [ChargeLimit, FullCharge], (mode & ConservationFlag) != 0 ? ChargeLimit : FullCharge);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 1 or 50) // ERROR_INVALID_FUNCTION, ERROR_NOT_SUPPORTED
        {
            return new(provider, [], null, BatteryControlIssue.FirmwareUnsupported);
        }
    }

    public void SetLimit(int percentage, int? resumeThreshold = null)
    {
        if (percentage is not (ChargeLimit or FullCharge)) throw new ArgumentOutOfRangeException(nameof(percentage));
        if (resumeThreshold.HasValue) throw new ArgumentOutOfRangeException(nameof(resumeThreshold));

        var endpoint = FindEndpoint() ?? throw new UtilityOperationException("This Lenovo model has no supported charging interface.");
        using var session = driver.Open(endpoint) ?? throw new UtilityOperationException("The Lenovo battery driver is unavailable.");
        if (endpoint == LenovoChargeEndpoint.PowerManager)
        {
            ApplyThresholds(session, percentage);
            return;
        }

        var mode = ReadChargeMode(session);
        var conservation = (mode & ConservationFlag) != 0;
        if (percentage == ChargeLimit && !conservation)
        {
            if ((mode & RapidChargeFlag) != 0) session.Send(ChargeMode, DisableRapidCharge);
            session.Send(ChargeMode, EnableConservation);
        }
        else if (percentage == FullCharge && conservation)
        {
            session.Send(ChargeMode, DisableConservation);
        }
    }

    private LenovoChargeEndpoint? FindEndpoint()
    {
        var product = wmi.Query(InventoryScope, "SELECT Name, Version FROM Win32_ComputerSystemProduct").FirstOrDefault();
        if (product?.GetValueOrDefault("Version") is string version &&
            version.TrimStart().StartsWith("ThinkPad ", StringComparison.OrdinalIgnoreCase))
        {
            // The threshold commands below address the primary battery only.
            return wmi.Query(InventoryScope, "SELECT DeviceID FROM Win32_Battery").Count == 1
                ? LenovoChargeEndpoint.PowerManager : null;
        }

        var model = (product?.GetValueOrDefault("Name") as string)?.Trim();
        if (model is not { Length: >= 4 }) return null;
        // EnergyDrv reports the mode, so only use machine types with a documented 80% cap.
        return model[..4].ToUpperInvariant() switch
        {
            "82RB" or "82RC" or "82RD" or "82RE" or "82Y9" or "82YA" or "82YB" or
            "83AG" or "83DE" or "83DF" or "83DG" or "83FD" or
            "83F0" or "83F1" or "83LY" or "83M0" or "83N2" or // Legion
            "82XT" or "82XU" or "82XV" or "82XW" or "82YC" or "83EU" or
            "83DV" or "83DX" or "83FQ" or "83GS" or "83JC" or
            "83JE" or "83JG" or "83Q1" => LenovoChargeEndpoint.EnergyManagement, // LOQ
            _ => null
        };
    }

    private static uint ReadChargeMode(ILenovoChargeSession session)
    {
        var mode = session.Send(ChargeMode, GetChargeMode);
        if (mode == uint.MaxValue || (mode & (ConservationFlag | RapidChargeFlag | NormalChargingFlag)) == 0)
            throw new UtilityOperationException("The Lenovo Energy Management driver returned an unknown charging mode.");
        return mode;
    }

    private static (int Start, int Stop) ReadThresholds(ILenovoChargeSession session)
    {
        // Read requests pass the battery number in the low byte. Writes use bits 8–9.
        var start = (int)(SendThreshold(session, GetStartThreshold, PrimaryBattery) & 0xff);
        var stop = (int)(SendThreshold(session, GetStopThreshold, PrimaryBattery) & 0xff);
        if (start >= FullCharge || stop > FullCharge)
            throw new UtilityOperationException("The Lenovo Power Manager driver returned invalid charging thresholds.");
        return (start, stop);
    }

    private static void ApplyThresholds(ILenovoChargeSession session, int percentage)
    {
        var (currentStart, _) = ReadThresholds(session);
        // The driver starts charging at or below its stored byte. The UI shows the exclusive threshold.
        const uint startBelow75 = RestartThreshold - 1;
        var start = percentage == ChargeLimit ? startBelow75 : 0u;
        var stop = percentage == ChargeLimit ? (uint)ChargeLimit : 0u;
        var startFirst = percentage == ChargeLimit && currentStart >= ChargeLimit;
        if (startFirst) SendThreshold(session, SetStartThreshold, PrimaryBatteryArgument | start);
        SendThreshold(session, SetStopThreshold, PrimaryBatteryArgument | stop);
        if (!startFirst) SendThreshold(session, SetStartThreshold, PrimaryBatteryArgument | start);
        SendThreshold(session, SetThresholdMode, percentage == ChargeLimit ? PrimaryBatteryArgument | ThresholdEnabled : ThresholdDisabled);

        if (ReadThresholds(session) != ((int)start, (int)stop))
            throw new UtilityOperationException("The Lenovo Power Manager driver did not confirm both charging thresholds.");
    }

    private static uint SendThreshold(ILenovoChargeSession session, uint command, uint argument)
    {
        var result = session.Send(command, argument);
        if ((result & ThresholdRejected) != 0)
            throw new UtilityOperationException("The Lenovo Power Manager driver rejected the charging request. Check the driver for this model.");
        return result;
    }
}
