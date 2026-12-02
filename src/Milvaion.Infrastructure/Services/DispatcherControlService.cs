using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Coordination;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Utils;
using System.Text.Json;

namespace Milvaion.Infrastructure.Services;

/// <summary>
/// Implementation of dispatcher control service. The stop state is shared so that an emergency stop
/// reaches every API instance and survives a restart; each instance keeps a local copy to read cheaply.
/// </summary>
public class DispatcherControlService(ILoggerFactory loggerFactory,
                                      IOptions<JobDispatcherOptions> dispatcherOptions,
                                      IKeyValueStore keyValues = null) : IDispatcherControlService
{
    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<DispatcherControlService>();
    private const string _stateKey = "dispatcher:emergency_stop";

    private readonly IKeyValueStore _keyValues = keyValues;
    private readonly Lock _stateLock = new();
    private readonly bool _enabledByConfiguration = dispatcherOptions.Value.Enabled;
    private volatile bool _enabled = dispatcherOptions.Value.Enabled;
    private string _stopReason;
    private DateTime? _stoppedAt;
    private string _stoppedBy;

    // Set while a local stop or resume has not been stored yet. Until it is, the shared state is out of date
    // and must not overwrite the local decision.
    private volatile bool _pendingPersist;

    /// <inheritdoc/>
    public bool IsEnabled => _enabled;

    /// <inheritdoc/>
    public void Stop(string reason, string username)
    {
        lock (_stateLock)
        {
            if (!_enabled)
            {
                _logger.Warning("Dispatcher already stopped by {User} at {Time}", _stoppedBy, _stoppedAt);
                return;
            }

            _enabled = false;
            _stopReason = reason;
            _stoppedAt = DateTime.UtcNow;
            _stoppedBy = username;
            _pendingPersist = true;
        }

        _logger.Fatal("EMERGENCY STOP activated by {User}. Reason: {Reason}. Dispatcher will pause after current cycle.", username, reason);

        TryPersist();
    }

    /// <inheritdoc/>
    public void Resume(string username)
    {
        string previousUser;
        TimeSpan downtime;

        lock (_stateLock)
        {
            if (_enabled)
            {
                _logger.Warning("Dispatcher already running");
                return;
            }

            downtime = _stoppedAt.HasValue ? DateTime.UtcNow - _stoppedAt.Value : TimeSpan.Zero;
            previousUser = _stoppedBy;

            _enabled = true;
            _stopReason = null;
            _stoppedAt = null;
            _stoppedBy = null;
            _pendingPersist = true;
        }

        _logger.Information("System RESUMED by {User}. Was stopped by {PreviousUser} for {Downtime}. Dispatcher will restart.", username, previousUser, downtime);

        TryPersist();
    }

    /// <inheritdoc/>
    public string GetStopReason()
    {
        lock (_stateLock)
        {
            if (_enabled)
                return null;

            return $"Stopped by {_stoppedBy} at {_stoppedAt:yyyy-MM-dd HH:mm:ss} UTC. Reason: {_stopReason}";
        }
    }

    /// <inheritdoc/>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_keyValues == null)
            return;

        if (_pendingPersist)
        {
            TryPersist();

            return;
        }

        try
        {
            var value = await _keyValues.GetAsync(_stateKey, cancellationToken);
            var state = value != null ? JsonSerializer.Deserialize<StopState>(value) : null;

            ApplySharedState(state);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Warning(ex, "Could not read the shared emergency stop state. Keeping the last known state.");
        }
    }

    private void ApplySharedState(StopState state)
    {
        lock (_stateLock)
        {
            // A local change raced this read; the next refresh sees it.
            if (_pendingPersist)
                return;

            // An instance switched off by configuration stays off; the shared state only carries the emergency stop.
            var shouldBeEnabled = state == null && _enabledByConfiguration;

            if (shouldBeEnabled == _enabled)
                return;

            _enabled = shouldBeEnabled;
            _stopReason = state?.Reason;
            _stoppedAt = state?.StoppedAt;
            _stoppedBy = state?.StoppedBy;

            _logger.Warning("Emergency stop state changed through another instance. Dispatcher enabled: {Enabled}", shouldBeEnabled);
        }
    }

    private void TryPersist()
    {
        if (_keyValues == null)
        {
            _pendingPersist = false;
            return;
        }

        try
        {
            StopState state;

            lock (_stateLock)
            {
                state = _enabled ? null : new StopState(_stopReason, _stoppedAt, _stoppedBy);
            }

            // Synchronous on purpose: this runs from the admin endpoint and the operator should learn right away if it failed.
            if (state == null)
                _keyValues.DeleteAsync(_stateKey).GetAwaiter().GetResult();
            else
                _keyValues.SetAsync(_stateKey, JsonSerializer.Serialize(state)).GetAwaiter().GetResult();

            _pendingPersist = false;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Could not store the shared emergency stop state. Other instances are not affected until it is stored; retrying on the next dispatcher cycle.");
        }
    }

    private sealed record StopState(string Reason, DateTime? StoppedAt, string StoppedBy);
}
