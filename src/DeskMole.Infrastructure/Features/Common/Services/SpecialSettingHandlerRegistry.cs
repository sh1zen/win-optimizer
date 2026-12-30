// File: src/DeskMole.Infrastructure/Features/Common/Services/SpecialSettingHandlerRegistry.cs
using DeskMole.Core.Features.Common.Interfaces;

namespace DeskMole.Infrastructure.Features.Common.Services;

public sealed class SpecialSettingHandlerRegistry(IReadOnlyDictionary<string, ISpecialSettingHandler> handlers)
    : ISpecialSettingHandlerRegistry
{
    public ISpecialSettingHandler? TryGet(string settingId)
        => handlers.TryGetValue(settingId, out var h) ? h : null;
}
