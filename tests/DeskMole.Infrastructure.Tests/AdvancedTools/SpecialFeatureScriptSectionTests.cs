using System.Text;
using FluentAssertions;
using DeskMole.Infrastructure.Features.AdvancedTools.ScriptSections;
using Xunit;

namespace DeskMole.Infrastructure.Tests.AdvancedTools;

public class SpecialFeatureScriptSectionTests
{
    [Fact]
    public void AppendUserCustomizationsScheduledTask_ContainsRegistrationPathAndErrorHandling()
    {
        var sb = new StringBuilder();

        SpecialFeatureScriptSection.AppendUserCustomizationsScheduledTask(sb, "    ");

        var output = sb.ToString();

        output.Should().Contain("USER CUSTOMIZATIONS SCHEDULED TASK");
        output.Should().Contain("Register-ScheduledTask");
        output.Should().Contain("DeskMoleUserCustomizations");
        output.Should().Contain("Optimizations.ps1");
        output.Should().Contain("try {");
        output.Should().Contain("} catch {");
    }

    [Fact]
    public void AppendCleanStartMenuSection_ContainsBothWindowsBranches()
    {
        var sb = new StringBuilder();

        SpecialFeatureScriptSection.AppendCleanStartMenuSection(sb, "    ");

        var output = sb.ToString();

        output.Should().Contain("$buildNumber");
        output.Should().Contain("OSVersion.Version.Build");
        output.Should().Contain("$buildNumber -ge 22000");
        output.Should().Contain("ConfigureStartPins");
        output.Should().Contain("{\"pinnedList\":[]}");
        output.Should().Contain("LayoutModification.xml");
        output.Should().Contain("LayoutModificationTemplate");
    }
}
