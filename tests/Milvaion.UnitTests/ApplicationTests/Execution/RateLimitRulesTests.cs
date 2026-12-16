using FluentAssertions;
using Milvaion.Application.Execution;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;

namespace Milvaion.UnitTests.ApplicationTests.Execution;

[Trait("Application Unit Tests", "Rate limit rules.")]
public class RateLimitRulesTests
{
    private static Dictionary<string, RateLimit> Limits(params RateLimit[] limits) => limits.ToDictionary(l => l.Name);

    [Theory]
    [InlineData(RateLimitWindow.Second, "2026-12-16T10:20:30.750Z", "2026-12-16T10:20:30Z", "2026-12-16T10:20:31Z")]
    [InlineData(RateLimitWindow.Minute, "2026-12-16T10:20:30Z", "2026-12-16T10:20:00Z", "2026-12-16T10:21:00Z")]
    [InlineData(RateLimitWindow.Hour, "2026-12-16T10:20:30Z", "2026-12-16T10:00:00Z", "2026-12-16T11:00:00Z")]
    [InlineData(RateLimitWindow.Day, "2026-12-16T23:59:59Z", "2026-12-16T00:00:00Z", "2026-12-17T00:00:00Z")]
    public void Windows_ShouldBeFixedAndUtc(RateLimitWindow window, string now, string start, string end)
    {
        var at = DateTime.Parse(now, null, System.Globalization.DateTimeStyles.AdjustToUniversal);

        RateLimitRules.WindowStart(window, at).Should().Be(DateTime.Parse(start, null, System.Globalization.DateTimeStyles.AdjustToUniversal));
        RateLimitRules.WindowEnd(window, at).Should().Be(DateTime.Parse(end, null, System.Globalization.DateTimeStyles.AdjustToUniversal));
        RateLimitRules.WindowStart(window, at).Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public void Takes_ShouldEvaluatePerKeyLimitsAndIgnoreKeysOfSharedOnes()
    {
        var limits = Limits(new RateLimit { Name = "erp-api", Limit = 600, Window = RateLimitWindow.Minute },
                            new RateLimit { Name = "per-customer", Limit = 100, Window = RateLimitWindow.Minute, PerKey = true });

        var takes = RateLimitRules.Takes(7,
                                         [new RateLimitUse { Name = "ERP-API", Key = "{{ input.customerId }}", Units = 2 },
                                          new RateLimitUse { Name = "per-customer", Key = "{{ input.customerId }}" }],
                                         limits, """{"customerId":"c-42"}""", out var unknown);

        unknown.Should().BeEmpty();
        takes.Should().HaveCount(2);
        takes.Single(t => t.Name == "erp-api").Should().Match<RateLimitTake>(t => t.Key == null && t.Units == 2 && t.Counter == "7:erp-api");
        takes.Single(t => t.Name == "per-customer").Should().Match<RateLimitTake>(t => t.Key == "c-42" && t.Units == 1 && t.Counter == "7:per-customer:c-42");
    }

    [Fact]
    public void Takes_ShouldAddUpUnitsOfOneCounterAndCutThemToTheLimit()
    {
        var limits = Limits(new RateLimit { Name = "api", Limit = 5, Window = RateLimitWindow.Second });

        var takes = RateLimitRules.Takes(1, [new RateLimitUse { Name = "api", Units = 3 }, new RateLimitUse { Name = "api", Units = 4 }], limits, null, out _);

        takes.Should().ContainSingle().Which.Units.Should().Be(5);
    }

    [Fact]
    public void Takes_ShouldLeaveOutUnknownLimits()
    {
        var takes = RateLimitRules.Takes(1, [new RateLimitUse { Name = "missing" }], Limits(), null, out var unknown);

        takes.Should().BeEmpty();
        unknown.Should().Equal("missing");
    }

    [Fact]
    public void Takes_WithLiteralKeys_ShouldNotEvaluateExpressions()
    {
        var limits = Limits(new RateLimit { Name = "per", Limit = 10, PerKey = true });

        var takes = RateLimitRules.Takes(1, [new RateLimitUse { Name = "per", Key = "{{ input.x }}" }], limits, """{"x":"a"}""", out _, literalKeys: true);

        takes.Single().Key.Should().Be("{{ input.x }}");
    }

    [Fact]
    public void Takes_ShouldBeOrderedByCounter_SoLocksAreTakenInOneOrder()
    {
        var limits = Limits(new RateLimit { Name = "b", Limit = 10 }, new RateLimit { Name = "a", Limit = 10 });

        var takes = RateLimitRules.Takes(1, [new RateLimitUse { Name = "b" }, new RateLimitUse { Name = "a" }], limits, null, out _);

        takes.Select(t => t.Name).Should().Equal("a", "b");
    }

    [Fact]
    public void Counter_ShouldHashLongKeys()
    {
        var counter = RateLimitRules.Counter(3, "per", new string('x', 500));

        counter.Should().StartWith("3:per:#");
        counter.Length.Should().BeLessThan(100);
        RateLimitRules.Counter(3, "per", new string('x', 500)).Should().Be(counter);
    }

    [Theory]
    [InlineData("erp-api", 600, true)]
    [InlineData("Erp-Api", 1, true)]
    [InlineData("erp api", 1, false)]
    [InlineData("", 1, false)]
    [InlineData("x", 0, false)]
    [InlineData("x", 100_000_001, false)]
    public void Check_ShouldValidateNameAndLimit(string name, int limit, bool valid)
        => (RateLimitRules.Check(name, limit) == null).Should().Be(valid);

    [Fact]
    public void WaitReason_ShouldNameTheLimitAndKey()
    {
        var take = new RateLimitTake("1:per:c", 1, "per", "c", 1, 100, RateLimitWindow.Minute);

        RateLimitRules.WaitReason(new RateLimitTakeResult(false, take, 100)).Should().Be("Waiting for rate limit 'per' for key 'c': 100/100 units spent this minute.");
    }
}
