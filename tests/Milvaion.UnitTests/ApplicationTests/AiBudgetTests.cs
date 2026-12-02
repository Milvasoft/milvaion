using FluentAssertions;
using Milvaion.Application.Features.Ai.Budgets;
using Milvaion.Application.Features.Ai.Connections;
using Milvaion.Domain;
using Milvaion.Domain.Enums;

namespace Milvaion.UnitTests.ApplicationTests;

[Trait("Application Unit Tests", "AI budgets: periods and validation.")]
public class AiBudgetTests
{
    private static readonly DateTime _now = new(2026, 12, 15, 13, 45, 0, DateTimeKind.Utc);

    [Fact]
    public void Periods_ShouldStartAtUtcCalendarBoundaries()
    {
        AiBudgetPeriods.StartOf(AiBudgetPeriod.Daily, _now).Should().Be(new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc));
        AiBudgetPeriods.StartOf(AiBudgetPeriod.Monthly, _now).Should().Be(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        AiBudgetPeriods.StartOf(AiBudgetPeriod.Monthly, _now).Kind.Should().Be(DateTimeKind.Utc);
    }

    [Theory]
    [InlineData("b", 1, true)]
    [InlineData("", 1, false)]
    [InlineData("b", 0, false)]
    [InlineData("b", -1, false)]
    public void Validator_ShouldCheckNameAndLimit(string name, int limit, bool expected)
        => new CreateAiBudgetCommandValidator().Validate(new CreateAiBudgetCommand { Name = name, Limit = limit }).IsValid.Should().Be(expected);

    [Fact]
    public void ApplyTo_ShouldAllowANewAlertOnlyWhenTheMeasureChanges()
    {
        var budget = new AiBudget { Name = "b", Limit = 5, Period = AiBudgetPeriod.Monthly, LastAlertedPeriodStart = _now };

        new UpdateAiBudgetCommand { Name = "renamed", Limit = 5, Action = AiBudgetAction.Stop }.ApplyTo(budget);
        budget.LastAlertedPeriodStart.Should().Be(_now);

        new UpdateAiBudgetCommand { Name = "renamed", Limit = 9 }.ApplyTo(budget);
        budget.LastAlertedPeriodStart.Should().BeNull();
    }

    [Fact]
    public void HasPrices_ShouldNeedBoth()
    {
        ((AiConnection)null).HasPrices().Should().BeFalse();
        new AiConnection { InputPricePerMillion = 1 }.HasPrices().Should().BeFalse();
        new AiConnection { InputPricePerMillion = 0, OutputPricePerMillion = 0 }.HasPrices().Should().BeTrue();
    }
}
