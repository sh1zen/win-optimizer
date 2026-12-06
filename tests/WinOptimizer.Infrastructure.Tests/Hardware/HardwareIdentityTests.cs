using Xunit;
using WinOptimizer.Infrastructure.Features.Hardware;

namespace WinOptimizer.Infrastructure.Tests.Hardware;

public sealed class HardwareIdentityTests
{
    [Theory]
    [InlineData(0x000106A5, 6, 0x1A, 5)]
    [InlineData(0x00A20F12, 0x19, 0x21, 2)]
    [InlineData(0x00A40523, 5, 2, 3)]
    public void DecodesExtendedX86IdentityOnlyForTheRelevantBaseFamily(int signature, int family, int model, int stepping) =>
        Assert.Equal((family, model, stepping), X86ProcessorIdentity.DecodeSignature(signature));

    [Theory]
    [InlineData(1, "Desktop", false)]
    [InlineData(2, "Laptop", true)]
    [InlineData(3, "Workstation", null)]
    [InlineData(4, "Enterprise Server", null)]
    [InlineData(5, "SOHO Server", null)]
    [InlineData(7, "Performance Server", null)]
    [InlineData(8, "Slate", null)]
    [InlineData(0, "Other (0)", null)]
    public void SystemTypePreservesTheLabelAndWhetherChassisFallbackIsNeeded(int type, string label, bool? hasLid)
    {
        Assert.Equal(label, ComputerHardware.DescribeSystemType(type));
        Assert.Equal(hasLid, ComputerHardware.HasLidFromSystemType(type));
    }
}
