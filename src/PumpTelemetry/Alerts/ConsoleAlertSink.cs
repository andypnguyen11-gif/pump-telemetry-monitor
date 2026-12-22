using System.Globalization;
using PumpTelemetry.Models;

namespace PumpTelemetry.Alerts;

/// <summary>Prints one colored line per alert. Only the single consumer calls it, so console color changes cannot interleave.</summary>
public sealed class ConsoleAlertSink : IAlertSink
{
    public static string Format(Alert alert) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{alert.Timestamp:HH:mm:ss.fff}  {alert.Type,-15}  {alert.DeviceId}  {alert.Detail}");

    public void Write(Alert alert)
    {
        Console.ForegroundColor = alert.Type switch
        {
            AlertType.PressureHigh => ConsoleColor.Red,
            AlertType.OutOfOrder => ConsoleColor.Yellow,
            AlertType.DeviceSilent => ConsoleColor.Cyan,
            AlertType.VibrationHigh => ConsoleColor.Magenta,
            AlertType.TemperatureHigh => ConsoleColor.DarkYellow,
            AlertType.FlowLow => ConsoleColor.Blue,
            AlertType.TrendWarning => ConsoleColor.Gray,
            _ => Console.ForegroundColor,
        };
        Console.WriteLine(Format(alert));
        Console.ResetColor();
    }
}
