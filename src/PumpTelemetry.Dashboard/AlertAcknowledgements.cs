using PumpTelemetry.Alerts;
using PumpTelemetry.Models;

namespace PumpTelemetry.Dashboard;

/// <summary>
/// Remembers which active alerts an operator has acknowledged. Acknowledging is something a person
/// does, so it lives here in the host and the detector knows nothing of it. An acknowledgement lasts as
/// long as the condition does: once the condition clears it is forgotten, so the next time it happens it
/// starts unacknowledged. The consumer and web requests both call this, so it takes a lock.
/// </summary>
public sealed class AlertAcknowledgements
{
    private readonly Lock _gate = new();
    private readonly HashSet<(string DeviceId, AlertType Type)> _acknowledged = [];
    private IReadOnlyList<ActiveAlertDto> _current = [];

    /// <summary>The active alerts as of the last handled message.</summary>
    public IReadOnlyList<ActiveAlertDto> Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <summary>
    /// Takes the conditions that are active now, forgets the acknowledgement of any that has cleared, and
    /// returns them marked with whether each is acknowledged.
    /// </summary>
    public IReadOnlyList<ActiveAlertDto> Update(IReadOnlyList<ActiveAlert> active)
    {
        lock (_gate)
        {
            _acknowledged.RemoveWhere(key => !active.Any(a => a.DeviceId == key.DeviceId && a.Type == key.Type));
            _current = active
                .Select(a => new ActiveAlertDto(a.DeviceId, a.Type, a.Severity, _acknowledged.Contains((a.DeviceId, a.Type))))
                .ToList();
            return _current;
        }
    }

    /// <summary>False when that alert is not active, and then nothing is remembered.</summary>
    public bool Acknowledge(string deviceId, AlertType type)
    {
        lock (_gate)
        {
            if (!_current.Any(a => a.DeviceId == deviceId && a.Type == type))
            {
                return false;
            }

            _acknowledged.Add((deviceId, type));
            _current = _current
                .Select(a => a.DeviceId == deviceId && a.Type == type ? a with { Acknowledged = true } : a)
                .ToList();
            return true;
        }
    }

    /// <summary>Forgets everything. A new run starts with a new detector and so with nothing active.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _acknowledged.Clear();
            _current = [];
        }
    }
}
