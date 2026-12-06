namespace WinOptimizer.Infrastructure.Features.Hardware.Amd;

internal static class AmdGraphics
{
    internal static bool IsIntegrated(string adapter) => adapter.Contains("radeon") &&
        adapter.Contains("graphics") && !adapter.Contains("rx ");
}
