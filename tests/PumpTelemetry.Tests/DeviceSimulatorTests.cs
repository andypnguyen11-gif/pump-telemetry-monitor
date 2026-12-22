using System.Threading.Channels;
using Microsoft.Extensions.Time.Testing;
using PumpTelemetry.Alerts;
using PumpTelemetry.Models;
using PumpTelemetry.Simulation;

namespace PumpTelemetry.Tests;

public class DeviceSimulatorTests
{
    private static readonly TimeSpan MinDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan MaxDelay = TimeSpan.FromMilliseconds(500);

    private static DeviceSimulator Simulator(DeviceProfile profile) => new(profile, TimeProvider.System);

    private static DeviceProfile Healthy(int seed = 1) => new() { DeviceId = "pump-1", Seed = seed };

    private static List<TelemetryReading> Take(DeviceSimulator simulator, int count) =>
        Enumerable.Range(0, count).Select(_ => simulator.NextReading()).ToList();

    [Fact]
    public void A_requested_spike_applies_to_the_next_reading_only()
    {
        var simulator = Simulator(Healthy());
        var untouched = Simulator(Healthy());
        simulator.RequestFault(DeviceFault.PressureSpike);

        var readings = Take(simulator, 2);
        var expected = Take(untouched, 2);

        Assert.Equal(130.0, readings[0].Pressure);
        Assert.Equal(expected[1].Pressure, readings[1].Pressure);
    }

    [Fact]
    public void A_requested_swap_exchanges_the_next_two_sequence_numbers()
    {
        var simulator = Simulator(Healthy());
        simulator.RequestFault(DeviceFault.SequenceSwap);

        var readings = Take(simulator, 3);

        Assert.Equal([2L, 1, 3], readings.Select(r => r.SequenceNumber));
    }

    [Fact]
    public void A_requested_silence_applies_to_the_next_delay_only()
    {
        var simulator = Simulator(Healthy());
        simulator.RequestFault(DeviceFault.Silence);

        simulator.NextReading();
        var silence = simulator.NextDelay();
        simulator.NextReading();
        var normal = simulator.NextDelay();

        Assert.Equal(TimeSpan.FromSeconds(7), silence);
        Assert.InRange(normal, MinDelay, MaxDelay);
    }

    [Fact]
    public void A_repeated_request_is_applied_once()
    {
        var simulator = Simulator(Healthy());
        simulator.RequestFault(DeviceFault.PressureSpike);
        simulator.RequestFault(DeviceFault.PressureSpike);

        var readings = Take(simulator, 2);

        Assert.Equal(130.0, readings[0].Pressure);
        Assert.InRange(readings[1].Pressure, 73.8, 76.2);
    }

    [Fact]
    public void DeviceId_comes_from_the_profile()
    {
        Assert.Equal("pump-1", Simulator(Healthy()).DeviceId);
    }

    [Fact]
    public void Sequence_numbers_increase_by_one_with_no_faults()
    {
        var readings = Take(Simulator(Healthy()), 20);

        Assert.Equal(Enumerable.Range(1, 20).Select(n => (long)n), readings.Select(r => r.SequenceNumber));
    }

    [Fact]
    public void Fault_setting_of_zero_means_the_fault_is_off()
    {
        var simulator = Simulator(Healthy() with { PressureSpikeEvery = 0, SequenceSwapEvery = 0, SilenceEvery = 0 });

        var readings = Take(simulator, 5);

        Assert.Equal([1L, 2, 3, 4, 5], readings.Select(r => r.SequenceNumber));
    }

    [Fact]
    public void Healthy_readings_carry_the_device_id_and_stay_in_the_normal_ranges()
    {
        var profile = Healthy();

        var readings = Take(Simulator(profile), 200);

        Assert.All(readings, r =>
        {
            Assert.Equal("pump-1", r.DeviceId);
            // The design point, give or take the sensor noise.
            Assert.InRange(r.Pressure, 73.8, 76.2);
            Assert.InRange(r.Temperature, 44.6, 45.4);
            Assert.InRange(r.Flow, 394.0, 406.0);
            Assert.InRange(r.Vibration, 0.92, 1.08);
            Assert.InRange(r.MotorCurrent, 41.58, 42.42);
        });
    }

    [Fact]
    public void Sequence_swap_fault_swaps_one_reading_with_the_next()
    {
        var simulator = Simulator(Healthy() with { SequenceSwapEvery = 5 });

        var readings = Take(simulator, 9);

        Assert.Equal([1L, 2, 3, 4, 6, 5, 7, 8, 9], readings.Select(r => r.SequenceNumber));
    }

    [Fact]
    public void Sequence_swap_fault_raises_exactly_one_OutOfOrder_alert_in_the_detector()
    {
        var simulator = Simulator(Healthy() with { SequenceSwapEvery = 5 });
        var detector = new AlertDetector(new AlertOptions(), new FakeTimeProvider());

        var alerts = Take(simulator, 9).SelectMany(reading => detector.Process(reading, receivedTimestamp: 0)).ToList();

        Assert.Equal(AlertType.OutOfOrder, Assert.Single(alerts).Type);
    }

    [Fact]
    public void Pressure_spike_fault_spikes_every_nth_reading_only()
    {
        var profile = Healthy() with { PressureSpikeEvery = 4, PressureSpikeValue = 130.0 };

        var readings = Take(Simulator(profile), 8);

        var spiked = readings.Where(r => r.Pressure > 100.0).ToList();
        Assert.Equal([4L, 8], spiked.Select(r => r.SequenceNumber));
        Assert.All(spiked, r => Assert.Equal(130.0, r.Pressure));
    }

    [Fact]
    public void Delays_stay_between_100_and_500_ms_with_no_faults()
    {
        var simulator = Simulator(Healthy());

        var delays = Enumerable.Range(0, 200).Select(_ =>
        {
            simulator.NextReading();
            return simulator.NextDelay();
        });

        Assert.All(delays, d => Assert.InRange(d, MinDelay, MaxDelay));
    }

    [Fact]
    public void Silence_fault_returns_the_silent_period_after_every_nth_reading_only()
    {
        var simulator = Simulator(Healthy() with { SilenceEvery = 3, SilenceDuration = TimeSpan.FromSeconds(7) });

        var delays = Enumerable.Range(0, 6).Select(_ =>
        {
            simulator.NextReading();
            return simulator.NextDelay();
        }).ToList();

        Assert.Equal(TimeSpan.FromSeconds(7), delays[2]);
        Assert.Equal(TimeSpan.FromSeconds(7), delays[5]);
        Assert.All(new[] { delays[0], delays[1], delays[3], delays[4] }, d => Assert.InRange(d, MinDelay, MaxDelay));
    }

    [Fact]
    public void Same_seed_produces_the_same_readings_and_delays()
    {
        static List<(long, double, double, double, double, double, TimeSpan)> Run(int seed)
        {
            var simulator = Simulator(Healthy(seed));
            return Enumerable.Range(0, 50).Select(_ =>
            {
                var r = simulator.NextReading();
                return (r.SequenceNumber, r.Pressure, r.Temperature, r.Flow, r.Vibration, r.MotorCurrent, simulator.NextDelay());
            }).ToList();
        }

        Assert.Equal(Run(seed: 42), Run(seed: 42));
        Assert.NotEqual(Run(seed: 42), Run(seed: 43));
    }

    [Fact]
    public void A_requested_machine_fault_starts_on_the_next_reading_and_runs_its_course()
    {
        var clock = new FakeTimeProvider();
        var simulator = new DeviceSimulator(Healthy(), clock);
        simulator.RequestFault(DeviceFault.BearingWear);

        // Time that passes before the next reading is not part of the fault.
        clock.Advance(TimeSpan.FromSeconds(30));
        var first = simulator.NextReading();
        clock.Advance(TimeSpan.FromSeconds(55));
        var tripped = simulator.NextReading();
        clock.Advance(TimeSpan.FromSeconds(15));
        var restarted = simulator.NextReading();

        Assert.InRange(first.Vibration, 0.92, 1.08);
        Assert.Equal((0.0, 0.0, 0.0), (tripped.Flow, tripped.Vibration, tripped.MotorCurrent));
        Assert.InRange(tripped.Temperature, 99.6, 100.4);
        Assert.InRange(restarted.Flow, 394.0, 406.0);
        Assert.InRange(restarted.Temperature, 44.6, 45.4);
    }

    [Fact]
    public void A_second_machine_fault_replaces_the_one_in_progress()
    {
        var clock = new FakeTimeProvider();
        var simulator = new DeviceSimulator(Healthy(), clock);
        simulator.RequestFault(DeviceFault.BearingWear);
        simulator.NextReading();
        clock.Advance(TimeSpan.FromSeconds(55));
        simulator.RequestFault(DeviceFault.DryRun);

        // The dry run begins here, from a running pump. The bearing fault would have tripped it by now.
        var replaced = simulator.NextReading();
        clock.Advance(TimeSpan.FromSeconds(20));
        var dry = simulator.NextReading();

        Assert.InRange(replaced.Flow, 394.0, 406.0);
        Assert.Equal(0.0, dry.Flow);
        Assert.InRange(dry.Temperature, 67.0, 67.8);
    }

    [Fact]
    public void A_machine_fault_does_not_change_the_sensor_noise_on_other_signals()
    {
        var clock = new FakeTimeProvider();
        var faulty = new DeviceSimulator(Healthy(), clock);
        var untouched = new DeviceSimulator(Healthy(), clock);
        faulty.RequestFault(DeviceFault.BearingWear);
        faulty.NextReading();
        untouched.NextReading();
        clock.Advance(TimeSpan.FromSeconds(27.5));

        var worn = faulty.NextReading();
        var healthy = untouched.NextReading();

        // Bearing wear leaves pressure and flow alone, so both pumps report the same noisy values.
        Assert.Equal((healthy.Pressure, healthy.Flow), (worn.Pressure, worn.Flow));
        Assert.InRange(worn.Vibration, 2.76, 3.25);
    }

    [Fact]
    public void A_scheduled_spike_replaces_only_the_pressure()
    {
        var spiking = Simulator(Healthy() with { PressureSpikeEvery = 1 }).NextReading();
        var healthy = Simulator(Healthy()).NextReading();

        Assert.Equal(130.0, spiking.Pressure);
        Assert.Equal(
            (healthy.Temperature, healthy.Flow, healthy.Vibration, healthy.MotorCurrent),
            (spiking.Temperature, spiking.Flow, spiking.Vibration, spiking.MotorCurrent));
    }

    [Fact]
    public void NextMessage_stamps_the_reading_with_the_time_it_was_received()
    {
        var clock = new FakeTimeProvider();
        var simulator = new DeviceSimulator(Healthy(), clock);
        clock.Advance(TimeSpan.FromSeconds(3));

        var message = simulator.NextMessage();

        Assert.Equal(clock.GetTimestamp(), message.ReceivedTimestamp);
        Assert.Equal(1, message.Value.SequenceNumber);
    }

    [Fact]
    public async Task RunAsync_writes_readings_and_stops_without_throwing_when_cancelled()
    {
        var channel = Channel.CreateUnbounded<TelemetryMessage>();
        using var cts = new CancellationTokenSource();
        var timeout = TimeSpan.FromSeconds(5);

        var run = Simulator(Healthy()).RunAsync(channel.Writer, cts.Token);
        var first = await channel.Reader.ReadAsync().AsTask().WaitAsync(timeout);
        cts.Cancel();
        await run.WaitAsync(timeout);

        var reading = Assert.IsType<TelemetryMessage.Reading>(first);
        Assert.Equal(1, reading.Value.SequenceNumber);
        Assert.True(run.IsCompletedSuccessfully);
    }
}
