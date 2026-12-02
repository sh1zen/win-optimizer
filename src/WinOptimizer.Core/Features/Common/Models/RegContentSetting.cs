namespace WinOptimizer.Core.Features.Common.Models;

public sealed record RegContentSetting
{
    public required string EnabledContent { get; init; }
    public required string DisabledContent { get; init; }
}
