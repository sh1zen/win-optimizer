using FluentAssertions;
using WinOptimizer.Core.Features.Common.Utils;
using Xunit;

namespace WinOptimizer.Core.Tests.Utils;

public class SearchHelperTests
{
    [Fact]
    public void RepeatedTermsCanShareOneFieldAcrossLargeQueries()
    {
        var query = SearchHelper.Prepare(string.Join(" ", Enumerable.Repeat("USB", 130)) + " device");
        Assert.True(query.Matches(["usb", "DEVICE"]));
        Assert.False(query.Matches(["usb"]));
    }

    [Fact]
    public void PreparedSearchRetainsLiteralTabsAndMatchesTermsAcrossFields()
    {
        var query = SearchHelper.Prepare("  POWER\tPLAN  Windows  ");
        Assert.True(query.Matches(["Power\tPlan", null, "Windows settings"]));
        Assert.False(query.Matches(["Power Plan", "Windows settings"]));
        Assert.False(query.Matches(["Power\tPlan", "Other settings"]));
        Assert.True(SearchHelper.Prepare(" \t ").Matches([]));
    }

    [Fact]
    public void PreparedSearch_MultiWordSearch_AllTermsMustMatch()
    {
        // Both "power" and "plan" must appear in at least one field each
        SearchHelper.Prepare("power plan").Matches(["Power Settings", "Active Plan"]).Should().BeTrue();
    }

    [Fact]
    public void PreparedSearch_NoFieldsWithText_ReturnsFalse()
    {
        var query = SearchHelper.Prepare("test");
        query.Matches([null, null]).Should().BeFalse();
        query.Matches([]).Should().BeFalse();
    }

    [Theory]
    [InlineData("𐐀İIΣϹÉ𐐨", "𐐨i")]
    [InlineData("ΟΣ", "ος")]
    [InlineData("Über", "über")]
    public void PreparedSearchRetainsInvariantLowercaseThenOrdinalMatching(string field, string term)
    {
        Assert.Equal(field.ToLowerInvariant().Contains(term.ToLowerInvariant()),
            SearchHelper.Prepare(term).Matches([field]));
        var longField = new string('A', 1024) + field;
        Assert.Equal(longField.ToLowerInvariant().Contains(term.ToLowerInvariant()),
            SearchHelper.Prepare(term).Matches([longField]));
    }
}
