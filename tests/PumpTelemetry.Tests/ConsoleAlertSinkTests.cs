using PumpTelemetry.Alerts;
using PumpTelemetry.Models;

namespace PumpTelemetry.Tests;

public class ConsoleAlertSinkTests
{
    [Fact]
    public void Format_shows_time_type_device_and_the_triggering_value_on_one_line()
    {
        var alert = new Alert(
            AlertType.PressureHigh,
            AlertSeverity.Critical,
            "pump-2",
            new DateTimeOffset(2026, 1, 1, 9, 5, 7, 42, TimeSpan.Zero),
            "pressure 130.0 psi is above 100.0");

        var line = ConsoleAlertSink.Format(alert);

        Assert.Equal("09:05:07.042  PressureHigh     pump-2  pressure 130.0 psi is above 100.0", line);
    }

    [Fact]
    public void Format_pads_shorter_alert_types_so_columns_line_up()
    {
        var alert = new Alert(AlertType.OutOfOrder, AlertSeverity.Warning, "pump-3", new DateTimeOffset(2026, 1, 1, 9, 5, 7, TimeSpan.Zero), "sequence 5 arrived after 6");

        var line = ConsoleAlertSink.Format(alert);

        Assert.Equal("09:05:07.000  OutOfOrder       pump-3  sequence 5 arrived after 6", line);
    }
}
