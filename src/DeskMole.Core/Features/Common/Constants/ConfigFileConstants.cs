using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeskMole.Core.Features.Common.Constants;

public static class ConfigFileConstants
{
    public const string CurrentVersion = "2.0";
    public const string DefaultExtension = "deskmole";
    public const string FileExtension = "." + DefaultExtension;
    public const string FileFilter = "DeskMole Configuration Files";
    public const string FilePattern = "*" + FileExtension;

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}
