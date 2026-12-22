using PumpTelemetry.Alerts;
using PumpTelemetry.Dashboard;
using PumpTelemetry.Models;

namespace PumpTelemetry.Tests;

public class AlertAcknowledgementsTests
{
    private static readonly ActiveAlert Vibration = new("P-101A", AlertType.VibrationHigh, AlertSeverity.Warning);
    private static readonly ActiveAlert Flow = new("P-201", AlertType.FlowLow, AlertSeverity.Critical);

    private readonly AlertAcknowledgements _acknowledgements = new();

    private static ActiveAlertDto Dto(ActiveAlert alert, bool acknowledged) =>
        new(alert.DeviceId, alert.Type, alert.Severity, acknowledged);

    [Fact]
    public void Active_alerts_start_unacknowledged()
    {
        var marked = _acknowledgements.Update([Vibration, Flow]);

        Assert.Equal([Dto(Vibration, false), Dto(Flow, false)], marked);
        Assert.Equal(marked, _acknowledgements.Current);
    }

    [Fact]
    public void Acknowledging_marks_that_alert_only_and_at_once()
    {
        _acknowledgements.Update([Vibration, Flow]);

        var accepted = _acknowledgements.Acknowledge("P-201", AlertType.FlowLow);

        Assert.True(accepted);
        Assert.Equal([Dto(Vibration, false), Dto(Flow, true)], _acknowledgements.Current);
    }

    [Fact]
    public void An_acknowledgement_lasts_while_the_alert_stays_active()
    {
        _acknowledgements.Update([Flow]);
        _acknowledgements.Acknowledge("P-201", AlertType.FlowLow);

        Assert.Equal([Dto(Flow, true)], _acknowledgements.Update([Flow]));
    }

    [Fact]
    public void An_acknowledgement_survives_a_change_of_severity()
    {
        _acknowledgements.Update([Vibration]);
        _acknowledgements.Acknowledge("P-101A", AlertType.VibrationHigh);
        var worse = Vibration with { Severity = AlertSeverity.Critical };

        Assert.Equal([Dto(worse, true)], _acknowledgements.Update([worse]));
    }

    [Fact]
    public void An_alert_that_clears_and_comes_back_starts_unacknowledged()
    {
        _acknowledgements.Update([Flow]);
        _acknowledgements.Acknowledge("P-201", AlertType.FlowLow);
        _acknowledgements.Update([]);

        Assert.Equal([Dto(Flow, false)], _acknowledgements.Update([Flow]));
    }

    [Theory]
    [InlineData("P-101A", AlertType.FlowLow)]
    [InlineData("P-301", AlertType.VibrationHigh)]
    public void An_alert_that_is_not_active_cannot_be_acknowledged(string deviceId, AlertType type)
    {
        _acknowledgements.Update([Vibration]);

        Assert.False(_acknowledgements.Acknowledge(deviceId, type));
        Assert.Equal([Dto(Vibration, false)], _acknowledgements.Current);
    }

    [Fact]
    public void Clearing_forgets_what_was_active_and_what_was_acknowledged()
    {
        _acknowledgements.Update([Flow]);
        _acknowledgements.Acknowledge("P-201", AlertType.FlowLow);

        _acknowledgements.Clear();

        Assert.Empty(_acknowledgements.Current);
        Assert.Equal([Dto(Flow, false)], _acknowledgements.Update([Flow]));
    }
}
