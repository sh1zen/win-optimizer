using System.Collections.Immutable;

namespace WinOptimizer.Infrastructure.Features.Hardware.Intel;

internal static class IntelStorageDrivers
{
    internal static readonly ImmutableArray<string> FileNameKeywords = ["iaahci", "iastor", "iastorac", "iastora", "iastorv", "vmd", "irst", "rst"];
}
