using System.Management;
using System.Runtime.InteropServices;
using WinOptimizer.Core.Features.Utilities;

namespace WinOptimizer.Infrastructure.Features.Utilities;

internal sealed record BatteryWmiBytePackage(string ClassName, string PropertyName, byte[] Bytes);

/// <summary>Disposable WMI boundary shared by battery inventory and OEM firmware providers.</summary>
internal interface IBatteryWmi
{
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Query(string scope, string query);
    IReadOnlyDictionary<string, object?> Invoke(string scope, string className, string method,
        IReadOnlyDictionary<string, object> arguments, string? resultProperty, string? instanceName = null);
    IReadOnlyDictionary<string, object?> InvokeWithStringArgument(string scope, string className, string method,
        string argument, string instanceName);
}

internal sealed class BatteryWmi : IBatteryWmi
{
    public IReadOnlyList<IReadOnlyDictionary<string, object?>> Query(string scope, string query)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, query);
            searcher.Options.Timeout = TimeSpan.FromSeconds(8);
            using var results = searcher.Get();
            var values = new List<IReadOnlyDictionary<string, object?>>();
            foreach (ManagementObject item in results)
            {
                using (item) values.Add(item.Properties.Cast<PropertyData>().ToDictionary(p => p.Name, p => (object?)p.Value, StringComparer.OrdinalIgnoreCase));
            }
            return values;
        }
        catch (ManagementException ex) when (scope != @"root\cimv2" && ex.ErrorCode is ManagementStatus.InvalidNamespace or ManagementStatus.InvalidClass)
        { return []; }
        catch (Exception ex) when (ex is ManagementException { ErrorCode: ManagementStatus.AccessDenied } || ex is COMException { HResult: unchecked((int)0x80070005) })
        { throw new UnauthorizedAccessException("Windows denied access to the battery interface. Run as administrator and check BIOS permissions.", ex); }
        catch (Exception ex) when (ex is ManagementException or COMException)
        { throw new UtilityOperationException($"Battery firmware query failed ({scope}): {ex.Message}", ex); }
    }

    /// <summary>Invokes a method on the selected endpoint; each OEM owns the meaning of its output fields.</summary>
    public IReadOnlyDictionary<string, object?> Invoke(string scope, string className, string method,
        IReadOnlyDictionary<string, object> arguments, string? resultProperty, string? instanceName = null) =>
        Invoke(scope, className, method, arguments, resultProperty, instanceName, null);

    /// <summary>Binds a documented positional string argument to its name in the installed WMI schema.</summary>
    public IReadOnlyDictionary<string, object?> InvokeWithStringArgument(string scope, string className, string method,
        string argument, string instanceName) => Invoke(scope, className, method, null, null, instanceName, argument);

    private static IReadOnlyDictionary<string, object?> Invoke(string scope, string className, string method,
        IReadOnlyDictionary<string, object>? arguments, string? resultProperty, string? instanceName, string? singleArgument)
    {
        try
        {
            var query = "SELECT * FROM " + className;
            if (instanceName != null)
                query += " WHERE InstanceName='" + instanceName.Replace("\\", "\\\\").Replace("'", "\\'") + "'";
            using var searcher = new ManagementObjectSearcher(scope, query);
            searcher.Options.Timeout = TimeSpan.FromSeconds(8);
            using var instances = searcher.Get();
            foreach (ManagementObject instance in instances)
            {
                using (instance)
                {
                    var hasInput = arguments is { Count: > 0 } || singleArgument != null;
                    using var input = hasInput ? instance.GetMethodParameters(method) : null;
                    if (input == null && hasInput)
                        throw new UtilityOperationException("The firmware method did not supply the expected input parameters.");
                    using var packages = new WmiInputPackages(instance.Scope);
                    if (singleArgument != null)
                    {
                        if (input!.Properties.Cast<PropertyData>().ToArray() is not [{ Type: CimType.String, IsArray: false } parameter])
                            throw new UtilityOperationException("The firmware method did not supply a single string input parameter.");
                        input[parameter.Name] = singleArgument;
                    }
                    else if (arguments != null)
                    {
                        foreach (var argument in arguments)
                            input![argument.Key] = argument.Value is BatteryWmiBytePackage package ? packages.Create(package) : argument.Value;
                    }
                    using var output = instance.InvokeMethod(method, input, new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(8) });
                    if (output == null)
                        throw new UtilityOperationException("The firmware returned no result for the charge-limit change.");
                    var values = ReadOutputProperties(output);
                    if (resultProperty != null)
                    {
                        if (values.GetValueOrDefault(resultProperty) is not { } status)
                            throw new UtilityOperationException("The firmware returned no result for the charge-limit change.");
                        var code = Convert.ToUInt32(status);
                        if (code != 0) throw new UtilityOperationException($"The firmware rejected the charge-limit change (code {code}). Check BIOS permissions and the BIOS password.");
                    }
                    return values;
                }
            }
            throw new UtilityOperationException("The OEM battery firmware interface is unavailable.");
        }
        catch (Exception ex) when (ex is ManagementException { ErrorCode: ManagementStatus.AccessDenied } || ex is COMException { HResult: unchecked((int)0x80070005) })
        { throw new UnauthorizedAccessException("Windows denied access to the battery interface. Run as administrator and check BIOS permissions.", ex); }
        catch (Exception ex) when (ex is ManagementException or COMException)
        { throw new UtilityOperationException($"Battery firmware method failed ({className}.{method}): {ex.Message}", ex); }
    }

    private static Dictionary<string, object?> ReadOutputProperties(ManagementBaseObject output)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (PropertyData property in output.Properties)
        {
            var value = property.Value;
            if (value is ManagementBaseObject embedded)
            {
                using (embedded) values.Add(property.Name, ReadOutputProperties(embedded));
            }
            else
            {
                values.Add(property.Name, value);
            }
        }
        return values;
    }

    private sealed class WmiInputPackages(ManagementScope scope) : IDisposable
    {
        private readonly List<ManagementBaseObject> _instances = [];

        public ManagementBaseObject Create(BatteryWmiBytePackage package)
        {
            using var type = new ManagementClass(scope, new ManagementPath(package.ClassName), null);
            var value = type.CreateInstance();
            _instances.Add(value);
            value[package.PropertyName] = package.Bytes;
            return value;
        }

        public void Dispose()
        {
            foreach (var instance in _instances) instance.Dispose();
        }
    }
}
