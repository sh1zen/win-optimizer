using FluentAssertions;
using System.ComponentModel;
using System.Runtime.InteropServices;
using DeskMole.Core.Features.Common.Native;
using Moq;
using DeskMole.Core.Features.Common.Interfaces;
using DeskMole.Core.Features.Common.Models;
using DeskMole.Core.Features.Optimize.Models;
using DeskMole.Infrastructure.Features.Common.Services;
using Xunit;

namespace DeskMole.Infrastructure.Tests.Services;

public class PowerSettingsQueryServiceTests
{
    private readonly Mock<ILogService> _mockLogService = new();
    private readonly PowerSettingsQueryService _service;

    public PowerSettingsQueryServiceTests()
    {
        _service = new PowerSettingsQueryService(_mockLogService.Object, new PowerSchemeOperations());
    }

    [Theory]
    [InlineData(5u)]
    [InlineData(87u)]
    [InlineData(234u)]
    public void EnumerateGuids_StopsAtFirstWindowsFailure(uint error)
    {
        var calls = new List<uint>();
        uint Read(uint index, IntPtr buffer, ref uint size)
        {
            calls.Add(index);
            return index == 0 ? error : PowerProf.ERROR_NO_MORE_ITEMS;
        }

        var failure = Assert.Throws<Win32Exception>(() =>
            PowerSettingsQueryService.EnumerateGuids("schemes", Read).ToList());
        failure.NativeErrorCode.Should().Be((int)error);
        calls.Should().Equal(0u);
    }

    [Fact]
    public void EnumerateGuids_ReadsCompleteIdentifiersUntilEnd()
    {
        Guid[] expected = [Guid.NewGuid(), Guid.NewGuid()];
        uint Read(uint index, IntPtr buffer, ref uint size)
        {
            if (index == expected.Length) return PowerProf.ERROR_NO_MORE_ITEMS;
            Marshal.StructureToPtr(expected[index], buffer, false);
            return PowerProf.ERROR_SUCCESS;
        }

        PowerSettingsQueryService.EnumerateGuids("settings", Read).Should().Equal(expected);
    }

    [Fact]
    public void EnumerateGuids_RejectsIncompleteIdentifier()
    {
        uint Read(uint index, IntPtr buffer, ref uint size)
        {
            size = 8;
            return index == 0 ? PowerProf.ERROR_SUCCESS : PowerProf.ERROR_NO_MORE_ITEMS;
        }

        Assert.Throws<InvalidDataException>(() =>
            PowerSettingsQueryService.EnumerateGuids("subgroups", Read).ToList());
    }

    #region GetAvailablePowerPlansAsync

    [Fact]
    public async Task GetAvailablePowerPlansAsync_ReturnsValidPlansWithActivePlanFirst()
    {
        // Act — this calls native PowerEnumerate APIs which may or may not work
        // in the test environment. The service handles exceptions gracefully.
        var result = await _service.GetAvailablePowerPlansAsync();

        result.Should().NotBeNull();
        result.Should().BeOfType<List<PowerPlan>>();
        foreach (var plan in result)
        {
            plan.Guid.Should().NotBeNullOrEmpty();
            plan.Name.Should().NotBeNullOrEmpty();
        }
        result.Count(p => p.IsActive).Should().BeLessOrEqualTo(1);
        if (result.Any(p => p.IsActive))
        {
            result.First().IsActive.Should().BeTrue();
        }
    }

    [Fact]
    public async Task GetAvailablePowerPlansAsync_CachesUntilInvalidated()
    {
        var result1 = await _service.GetAvailablePowerPlansAsync();
        var result2 = await _service.GetAvailablePowerPlansAsync();
        result2.Should().BeSameAs(result1);

        _service.InvalidateCache();
        _service.InvalidateCache();
        _service.InvalidateCache();

        var refreshed = await _service.GetAvailablePowerPlansAsync();
        refreshed.Should().NotBeNull();
        refreshed.Should().NotBeSameAs(result1);
    }

    #endregion

    #region GetActivePowerPlanAsync

    [Fact]
    public async Task GetActivePowerPlanAsync_ReturnsNonNullPlan()
    {
        // Act
        var result = await _service.GetActivePowerPlanAsync();

        // Assert
        result.Should().NotBeNull();
        result.IsActive.Should().BeTrue();
        result.Name.Should().NotBeNullOrEmpty();
    }

    #endregion

    #region GetPowerSettingACDCValuesAsync

    [Fact]
    public async Task GetPowerSettingACDCValuesAsync_MalformedGuid_ReturnsNullsAndLogs()
    {
        // Arrange
        var powerCfgSetting = new PowerCfgSetting
        {
            SubgroupGuid = "not-a-valid-guid",
            SettingGuid = "also-not-valid",
            RecommendedValueAC = null,
            RecommendedValueDC = null,
            DefaultValueAC = null,
            DefaultValueDC = null
        };

        // Act
        var result = await _service.GetPowerSettingACDCValuesAsync(powerCfgSetting);

        // Assert — the method catches exceptions and returns nulls
        result.acValue.Should().BeNull();
        result.dcValue.Should().BeNull();
        _mockLogService.Verify(
            l => l.Log(Core.Features.Common.Enums.LogLevel.Error, It.IsAny<string>()),
            Times.Once);
    }

    #endregion

    #region GetAllPowerSettingsACDCAsync

    [Theory]
    [InlineData("not-a-valid-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task GetAllPowerSettingsACDCAsync_InvalidOrEmptyGuid_ReturnsEmptyDictionary(string guid)
    {
        var result = await _service.GetAllPowerSettingsACDCAsync(guid);

        // Assert
        result.Should().NotBeNull();
        result.Should().BeEmpty();
    }

    #endregion

    #region IsSettingHardwareControlledAsync

    [Fact]
    public async Task IsSettingHardwareControlledAsync_MalformedGuid_ReturnsFalse()
    {
        // Arrange
        var powerCfgSetting = new PowerCfgSetting
        {
            SubgroupGuid = "invalid-guid",
            SettingGuid = "also-invalid",
            RecommendedValueAC = null,
            RecommendedValueDC = null,
            DefaultValueAC = null,
            DefaultValueDC = null
        };

        // Act — the exception path returns (null, null) for capabilities,
        // so min == 0 && max == 0 will be false because null != 0
        var result = await _service.IsSettingHardwareControlledAsync(powerCfgSetting);

        // Assert
        result.Should().BeFalse();
    }

    #endregion
}
