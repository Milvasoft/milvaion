using FluentAssertions;
using Milvaion.Application.Features.Account.Preferences;
using System.Text.Json;

namespace Milvaion.UnitTests.ApplicationTests;

[Trait("Application Unit Tests", "Account preferences: reading, merging and key rules.")]
public class AccountPreferencesTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("[1,2]")]
    [InlineData("not json")]
    public void Read_ShouldGiveEmpty_WhenNothingUsableIsStored(string stored)
    {
        AccountPreferences.Read(stored).Should().BeEmpty();
    }

    [Fact]
    public void Merge_ShouldReplaceChangedKeys_AndKeepTheOthers()
    {
        var stored = AccountPreferences.Read("""{"workflowView":"workspace","theme":"dark"}""");

        var merged = AccountPreferences.Merge(stored, new Dictionary<string, JsonElement> { ["workflowView"] = Json("\"classic\"") });

        merged["workflowView"].GetString().Should().Be("classic");
        merged["theme"].GetString().Should().Be("dark");
    }

    [Fact]
    public void Merge_ShouldRemoveKey_WhenItsValueIsNull()
    {
        var stored = AccountPreferences.Read("""{"workflowView":"classic","theme":"dark"}""");

        var merged = AccountPreferences.Merge(stored, new Dictionary<string, JsonElement> { ["workflowView"] = Json("null") });

        merged.Should().ContainKey("theme").And.NotContainKey("workflowView");
    }

    [Fact]
    public void Write_ShouldGiveNull_WhenNoPreferenceIsLeft_AndRoundTripOtherwise()
    {
        AccountPreferences.Write([]).Should().BeNull();

        var json = AccountPreferences.Write(new Dictionary<string, JsonElement> { ["list.pageSize"] = Json("50"), ["panel"] = Json("""{"open":true}""") });

        var read = AccountPreferences.Read(json);
        read["list.pageSize"].GetInt32().Should().Be(50);
        read["panel"].GetProperty("open").GetBoolean().Should().BeTrue();
    }

    [Theory]
    [InlineData("workflowView", true)]
    [InlineData("jobs.list-view_mode", true)]
    [InlineData("", false)]
    [InlineData("has space", false)]
    [InlineData("a/b", false)]
    [InlineData("çalışma", false)]
    public void IsValidKey_ShouldAcceptOnlySimpleNames(string key, bool expected)
    {
        AccountPreferences.IsValidKey(key).Should().Be(expected);
    }

    [Fact]
    public void IsValidKey_ShouldRejectTooLongNames()
    {
        AccountPreferences.IsValidKey(new string('a', AccountPreferences.MaxKeyLength + 1)).Should().BeFalse();
    }
}
