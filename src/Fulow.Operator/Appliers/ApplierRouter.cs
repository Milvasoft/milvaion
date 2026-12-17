using Fulow.Operator.Reconciliation;
using Fulow.Operator.Resources;

namespace Fulow.Operator.Appliers;

/// <summary>
/// Jobs and workflows go through the CLI, calendars through the calendar endpoints.
/// </summary>
public sealed class ApplierRouter(CliApplier cli, CalendarApplier calendars) : IApplierRouter
{
    /// <inheritdoc/>
    public IFulowApplier For(ResourceKind kind) => kind == ResourceKinds.Calendar ? calendars : cli;
}
