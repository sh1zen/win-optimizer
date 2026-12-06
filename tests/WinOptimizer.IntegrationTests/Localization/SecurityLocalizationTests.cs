using System.Text.Json;
using WinOptimizer.Core.Features.Security;
using WinOptimizer.IntegrationTests.Helpers;
using Xunit;

namespace WinOptimizer.IntegrationTests.Localization;

/// <summary>Checks that English resources define the labels derived from security enums.</summary>
public sealed class SecurityLocalizationTests
{
    [Fact]
    public void EnglishResourcesIncludeAllEnumDerivedSecurityLabels()
    {
        var directory = Path.Combine(TestContext.SolutionDir, "src", "WinOptimizer.UI", "Features", "Common", "Localization");
        var keys = Enum.GetNames<SecurityCheckId>().SelectMany(id => new[] { "Security_Check_" + id, "Security_Description_" + id, "Security_Action_" + id })
            .Concat(Enum.GetNames<SecurityArea>().Select(area => "Security_Area_" + area))
            .Concat(Enum.GetNames<SecurityArea>().Select(area => "Security_CoverageDescription_" + area))
            .Concat(Enum.GetNames<SecurityCheckState>().Select(state => "Security_Status_" + state)).ToArray();
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "en.json")));
        foreach (var key in keys)
            Assert.True(document.RootElement.TryGetProperty(key, out _), $"Missing {key} in en.json.");
    }
}
