using FluentAssertions;
using Milvaion.Application.Dtos.AiUsageDtos;
using Milvaion.Application.Features.Ai.Usage;

namespace Milvaion.UnitTests.ApplicationTests;

[Trait("Application Unit Tests", "AI usage summary.")]
public class AiUsageSummaryTests
{
    [Fact]
    public void KnownCost_ShouldBeUnknownOnlyWhenEveryCallIs()
    {
        GetAiUsageSummaryQueryHandler.KnownCost(new AiUsageTotalsDto { Calls = 2, UnknownCostCalls = 2, Cost = 0m }).Should().BeNull();
        GetAiUsageSummaryQueryHandler.KnownCost(new AiUsageTotalsDto { Calls = 2, UnknownCostCalls = 1, Cost = 3m }).Should().Be(3m);
        GetAiUsageSummaryQueryHandler.KnownCost(new AiUsageTotalsDto { Calls = 1, Cost = 0m }).Should().Be(0m, "a free model is not an unknown cost");
        GetAiUsageSummaryQueryHandler.KnownCost(new AiUsageTotalsDto()).Should().Be(0m);
    }

    [Fact]
    public void Validator_ShouldRefuseAReversedRange()
    {
        var now = DateTime.UtcNow;

        new GetAiUsageSummaryQueryValidator().Validate(new GetAiUsageSummaryQuery { From = now, To = now.AddDays(-1) }).IsValid.Should().BeFalse();
        new GetAiUsageSummaryQueryValidator().Validate(new GetAiUsageSummaryQuery()).IsValid.Should().BeTrue();
    }
}
