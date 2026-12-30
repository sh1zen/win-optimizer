// File: src/DeskMole.Infrastructure/Features/Common/Services/SpecialDiscoveryRegistry.cs
using DeskMole.Core.Features.Common.Interfaces;

namespace DeskMole.Infrastructure.Features.Common.Services;

public sealed class SpecialDiscoveryRegistry(IReadOnlyList<ISpecialSettingHandler> handlers)
    : ISpecialDiscoveryRegistry
{
    public IEnumerable<ISpecialSettingHandler> All => handlers;
}
