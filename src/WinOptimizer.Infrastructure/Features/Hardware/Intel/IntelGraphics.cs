namespace WinOptimizer.Infrastructure.Features.Hardware.Intel;

internal static class IntelGraphics
{
    internal static bool IsIntegrated(string adapter) => adapter.Contains("intel") &&
        (adapter.Contains("uhd") || adapter.Contains("hd graphics") || adapter.Contains("iris"));
}
