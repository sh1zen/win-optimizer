// File: tests/DeskMole.Infrastructure.Tests/Services/SpecialSettingHandlerRegistryTests.cs
using FluentAssertions;
using Moq;
using DeskMole.Core.Features.Common.Interfaces;
using DeskMole.Infrastructure.Features.Common.Services;
using Xunit;

namespace DeskMole.Infrastructure.Tests.Services;

public class SpecialSettingHandlerRegistryTests
{
    [Fact]
    public void TryGet_ResolvesHandlersByIdAndReturnsNullForAnUnknownId()
    {
        var power = new Mock<ISpecialSettingHandler>().Object;
        var update = new Mock<ISpecialSettingHandler>().Object;
        var sut = new SpecialSettingHandlerRegistry(new Dictionary<string, ISpecialSettingHandler>
        {
            ["power-plan-selection"] = power,
            ["updates-policy-mode"] = update,
        });

        sut.TryGet("power-plan-selection").Should().BeSameAs(power);
        sut.TryGet("updates-policy-mode").Should().BeSameAs(update);
        sut.TryGet("nope").Should().BeNull();
    }
}
