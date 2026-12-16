using Milvaion.Operator.Reconciliation;
using Milvaion.Operator.Resources;

namespace Milvaion.Operator.Appliers;

/// <summary>
/// Jobs and workflows go through the CLI, calendars through the calendar endpoints.
/// </summary>
public sealed class ApplierRouter(CliApplier cli, CalendarApplier calendars) : IApplierRouter
{
    /// <inheritdoc/>
    public IMilvaionApplier For(ResourceKind kind) => kind == ResourceKinds.Calendar ? calendars : cli;
}
