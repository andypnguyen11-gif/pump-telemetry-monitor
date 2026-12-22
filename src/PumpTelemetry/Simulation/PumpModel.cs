namespace PumpTelemetry.Simulation;

/// <summary>
/// What a centrifugal pump's instruments read, healthy or partway through a fault. Pure functions with no
/// noise and no clock, so every input has one exact answer.
///
/// It works in fractions of the design point. With q as flow and h as pressure, both 1 at the design point:
/// the pump can deliver h = s - (s - 1)q², and the piping needs h = h0 + (1 - h0)q²/v², where v is how far
/// the discharge valve is open. The pump runs where the two curves meet.
///
/// Real faults take hours to weeks. Each one here is squeezed into under a minute so it can be watched.
/// </summary>
public static class PumpModel
{
    /// <summary>Pressure with the discharge fully shut, as a fraction of the design pressure.</summary>
    public const double ShutoffHead = 1.45;

    /// <summary>The pressure the piping needs before any water moves: the height it is lifted.</summary>
    public const double StaticHead = 0.4;

    /// <summary>What the discharge gauge reads with the pump stopped.</summary>
    public const double StoppedHead = 0.1;

    public const double HealthyVibration = 1.0;

    public const double HealthyTemperature = 45.0;

    /// <summary>The share of full load current a motor draws when its pump moves no water.</summary>
    private const double NoFlowCurrent = 0.45;

    /// <summary>How long a machine fault lasts from start to a healthy pump again. Null for the other faults.</summary>
    public static TimeSpan? Duration(DeviceFault fault) => fault switch
    {
        DeviceFault.BearingWear => TimeSpan.FromSeconds(70),
        DeviceFault.Cavitation => TimeSpan.FromSeconds(45),
        DeviceFault.BlockedDischarge => TimeSpan.FromSeconds(35),
        DeviceFault.DryRun => TimeSpan.FromSeconds(45),
        _ => null,
    };

    public static PumpSignals Healthy(PumpSpec spec) => Running(spec);

    /// <summary>
    /// The signals <paramref name="elapsed"/> into a machine fault. Healthy once the fault has run its
    /// course, and for a fault that is not a machine fault.
    /// </summary>
    public static PumpSignals Signals(PumpSpec spec, DeviceFault scenario, TimeSpan elapsed)
    {
        var t = elapsed.TotalSeconds;
        if (Duration(scenario) is not { } duration || elapsed >= duration)
        {
            return Healthy(spec);
        }

        return scenario switch
        {
            DeviceFault.BearingWear => BearingWear(spec, t),
            DeviceFault.Cavitation => Cavitation(spec, t),
            DeviceFault.BlockedDischarge => BlockedDischarge(spec, t),
            _ => DryRun(spec, t),
        };
    }

    // A worn bearing shows in vibration first, and long before anything else. Heat follows as the damage
    // grows, and the motor works a little harder against the friction. The pump is tripped on temperature.
    private static PumpSignals BearingWear(PumpSpec spec, double t)
    {
        const double TripAt = 55.0;
        if (t >= TripAt)
        {
            return Stopped(spec, HealthyTemperature + (55.0 * Math.Exp(-(t - TripAt) / 4.0)));
        }

        var wear = t / TripAt;
        return Running(
            spec,
            vibration: Math.Exp(2.2 * wear),
            temperature: HealthyTemperature + (55.0 * wear * wear * wear),
            load: 1.0 + (0.15 * wear * wear));
    }

    // Too little pressure at the inlet, and the water boils in the impeller. The pump delivers less, and
    // what it delivers is erratic. The collapsing bubbles shake the casing.
    private static PumpSignals Cavitation(PumpSpec spec, double t)
    {
        var severity = t < 15.0 ? t / 15.0 : t < 35.0 ? 1.0 : (45.0 - t) / 10.0;
        return Running(
            spec,
            suctionLoss: 0.3 * severity,
            vibration: HealthyVibration + (5.0 * severity),
            temperature: HealthyTemperature + (5.0 * severity),
            roughness: 1.0 + (6.0 * severity));
    }

    // The discharge valve closes. The pump climbs its curve toward shutoff: pressure up, flow and current
    // down. With little water passing through to carry heat away, it warms. Tripped on pressure.
    private static PumpSignals BlockedDischarge(PumpSpec spec, double t)
    {
        const double TripAt = 22.0;
        const double WarmsFrom = 12.0;
        const double DegreesPerSecond = 0.8;
        if (t >= TripAt)
        {
            var atTrip = DegreesPerSecond * (TripAt - WarmsFrom);
            return Stopped(spec, HealthyTemperature + (atTrip * Math.Exp(-(t - TripAt) / 4.0)));
        }

        var valve = 1.0 - (0.95 * t / 25.0);
        var flow = FlowFraction(valve, suctionLoss: 0.0);
        return Running(
            spec,
            valve: valve,
            vibration: HealthyVibration + (1.5 * (1.0 - flow)),
            temperature: HealthyTemperature + (DegreesPerSecond * Math.Max(0.0, t - WarmsFrom)));
    }

    // The inlet runs out of water. Pressure and flow fall away and the motor, with nothing to push, draws
    // far less than usual. The parts that the water used to cool heat up. Tripped on temperature.
    private static PumpSignals DryRun(PumpSpec spec, double t)
    {
        const double TripAt = 40.0;
        const double DryAt = 4.0;
        const double DegreesPerSecond = 1.4;
        if (t >= TripAt)
        {
            var atTrip = DegreesPerSecond * (TripAt - DryAt);
            return Stopped(spec, HealthyTemperature + (atTrip * Math.Exp(-(t - TripAt) / 1.5)));
        }

        var dry = Math.Min(1.0, t / DryAt);
        return Running(
            spec,
            suctionLoss: dry,
            vibration: HealthyVibration + (2.5 * dry),
            temperature: HealthyTemperature + (DegreesPerSecond * Math.Max(0.0, t - DryAt)),
            load: 1.0 - (0.3 * dry));
    }

    private static PumpSignals Running(
        PumpSpec spec,
        double valve = 1.0,
        double suctionLoss = 0.0,
        double vibration = HealthyVibration,
        double temperature = HealthyTemperature,
        double load = 1.0,
        double roughness = 1.0)
    {
        var flow = FlowFraction(valve, suctionLoss);

        // With no flow the gauge shows whatever the pump can still make against a closed column of water.
        var head = flow > 0.0
            ? StaticHead + ((1.0 - StaticHead) * flow * flow / (valve * valve))
            : (1.0 - suctionLoss) * ShutoffHead;

        return new PumpSignals(
            Pressure: spec.DesignPressure * Math.Max(head, StoppedHead),
            Temperature: temperature,
            Flow: spec.DesignFlow * flow,
            Vibration: vibration,
            MotorCurrent: spec.FullLoadCurrent * (NoFlowCurrent + ((1.0 - NoFlowCurrent) * flow)) * load,
            Roughness: roughness);
    }

    private static PumpSignals Stopped(PumpSpec spec, double temperature) => new(
        Pressure: spec.DesignPressure * StoppedHead,
        Temperature: temperature,
        Flow: 0.0,
        Vibration: 0.0,
        MotorCurrent: 0.0);

    // Where the pump curve, scaled down by any loss of suction, meets the system curve.
    private static double FlowFraction(double valve, double suctionLoss)
    {
        var pump = 1.0 - suctionLoss;
        var available = (pump * ShutoffHead) - StaticHead;
        if (available <= 0.0)
        {
            return 0.0;
        }

        return Math.Sqrt(available / ((pump * (ShutoffHead - 1.0)) + ((1.0 - StaticHead) / (valve * valve))));
    }
}
