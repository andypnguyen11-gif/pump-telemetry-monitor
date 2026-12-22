# Pump Telemetry Monitor

[![CI](https://github.com/andypnguyen11-gif/pump-telemetry-monitor/actions/workflows/ci.yml/badge.svg)](https://github.com/andypnguyen11-gif/pump-telemetry-monitor/actions/workflows/ci.yml)

A small C# console app that simulates telemetry from four pumps and prints an alert when a reading looks abnormal:

- pressure above a threshold
- a sequence number that arrives out of order
- a device that has been silent for more than 5 seconds

It is one process with no UI, database, or network. The interesting part is the concurrency: several producers, one channel, one consumer, and a clean shutdown.

## Run it

Requires the .NET 10 SDK.

```bash
dotnet run --project src/PumpTelemetry
dotnet test
```

All three alert types appear within about 30 seconds. Press Ctrl+C to stop.

```text
Pump Telemetry Monitor: 4 devices running. Press Ctrl+C to stop.
23:10:54.651  PressureHigh  pump-2  pressure 130.0 psi is above 100.0
23:10:56.857  OutOfOrder    pump-3  sequence 20 arrived after 21
23:11:04.076  DeviceSilent  pump-4  no reading for 5.6 s
Stopped. Readings processed: 352, alerts raised: 12, readings dropped: 0, messages failed: 0.
```

Times are UTC. `pump-1` is healthy; the other three each have one fault switched on in `Program.cs`.

## Run it in a container

The dashboard host runs the same pipeline behind a web page, and it ships as one container image. This needs only Docker.

```bash
docker compose up --build
```

| Address | What it is |
|---|---|
| http://localhost:8080 | The live page |
| http://localhost:3001 | A Grafana dashboard: throughput, alerts, drops, channel depth and wait, rows stored |
| http://localhost:9090 | Prometheus, which receives the metrics over OTLP |

In this setup the pumps are a separate container that publishes readings to an MQTT broker (Mosquitto), and the app subscribes. Stop them (`docker compose stop devices`) and all four pumps raise a silence alert within about six seconds.

This also starts Postgres. The host stores every handled reading and every alert in it, in batches, and the page shows alerts from before it was opened. Stop the database while it runs (`docker compose stop postgres`) and the pipeline carries on: the page counts the rows it could not store.

[docs/learning-ui.md](docs/learning-ui.md) describes the page and what to try on it.

## Architecture

```text
DeviceSimulator x4 ──┐
                     ├──> Channel<TelemetryMessage> ──> TelemetryPipeline ──> AlertDetector ──> IAlertSink
SilenceWatchdog ─────┘    bounded, DropOldest           single consumer       plain class       console
```

- **`DeviceSimulator`**: one task per device. It builds a reading, stamps it with the time it was received, writes it to the channel, and waits 100 to 500 ms.
- **`SilenceWatchdog`**: writes a tick message, stamped the same way, to the same channel once per second.
- **`TelemetryPipeline`**: owns the channel and the single loop that reads it.
- **`AlertDetector`**: a synchronous class with per-device state in a dictionary. It knows nothing about tasks, channels, or the console.
- **`IAlertSink`**: where alerts go. The app prints them; tests collect them in a list.

`Architecture.md` has the full component and shutdown diagrams.

## Concurrency approach

- **One consumer owns all alert state.** Every message is handled on one logical thread, so the detector needs no locks and each device's readings are handled in the order they arrived.
- **Producers never wait.** The channel is bounded (1,000) with `DropOldest`. If the consumer falls behind, the oldest message is discarded, memory stays capped, and no device stalls. For telemetry the newest reading is the most useful one. The cost is possible data loss under sustained overload, so dropped readings are counted and printed at shutdown. At about 15 messages per second, it would take over a minute of consumer stall to fill the channel.
- **Silence checks travel through the channel.** A separate timer reading the detector's state would need a lock. A tick message runs the check on the consumer like everything else.
- **One piece of shared state.** The channel's drop callback runs on producer threads, so the dropped readings counter uses `Interlocked`. Nothing else is shared.
- **Shutdown has a fixed order.**
  1. Ctrl+C cancels a token. The handler sets `e.Cancel = true` so the runtime does not end the process straight away.
  2. Every producer and the watchdog stop.
  3. Only then is the channel writer completed. Completing it earlier would make a late write throw.
  4. The consumer reads whatever is still buffered and ends on its own. It takes no cancellation token on the read, because cancelling it would throw away buffered readings.
  5. A summary line prints the totals.
- **A failing message cannot end the loop.** An exception while handling one message is counted and written to stderr, and the consumer carries on. Each alert is written on its own, so one that cannot be written does not take the other alerts from the same message with it.
- **A failing producer or consumer stops the app.** A producer task only ends when it is cancelled or when it fails, and the consumer only ends early when it fails. The first task to end triggers the same orderly shutdown, and the failure is then reported. Without this, a consumer that had stopped would leave the devices filling the channel with readings nobody reads.

## Behavior decisions

- **Pressure:** every reading strictly above the threshold (100 psi) alerts. There is no cooldown.
- **Out of order:** a reading alerts when its sequence number is at or below the highest one seen for that device, so a duplicate also alerts. The mark never moves backwards: after 2, 10, 3, a reading numbered 4 still alerts.
- **Gaps:** a jump forward (5, then 8) does not alert. A dropped reading looks like a gap, so alerting on gaps would create noise during overload.
- **Alert text:** numbers are formatted with the invariant culture, so an alert reads the same on every machine whatever its regional settings.
- **Silence:** measured from when the app received the last reading, not from the device's own clock. Readings and ticks are stamped when they are written to the channel, and the quiet time is the gap between those two stamps. A consumer that falls behind, for example while console output is paused, therefore cannot make a sending device look silent or hide a silent one. The quiet time is elapsed time from a monotonic timestamp, so a correction to the system clock cannot fake a silence or hide a real one. A device alerts once per outage and the alert resets when it sends again.

## Known limitations

- A device that never sends a first reading is not tracked, so it never raises a silence alert. Registering the expected device ids at startup would fix this.
- Silence is checked once per second, so an alert can arrive up to a second after the 5 second mark.
- Readings can be dropped under sustained overload. They are counted, not recovered.
- Thresholds and device profiles are set in code.

## Tests

49 tests run in well under a second, and none of them sleeps to wait for a result.

- **Detector:** pressure boundaries, ordering, duplicates, gaps, independent devices, silence, a consumer that falls behind, and alert text that stays the same under a different culture. Silence tests use `FakeTimeProvider` to move the clock, and a small test clock to step the time of day on its own.
- **Simulator:** the logic lives in `NextReading()`, `NextMessage()`, and `NextDelay()`, which never wait, so tests call them directly: sequence numbers, each fault, delay ranges, and repeatability from a seed.
- **Pipeline:**
  - Ordering under load: 5 producers write 1,000 readings each in parallel; exactly 5,000 are processed with no out-of-order alerts.
  - Drop accounting: 25 readings into a channel of 10 before the consumer starts; exactly 15 are dropped and the newest 10 are processed.
  - Drain: readings still buffered when the writer completes are all processed.
  - A failing message is counted and the loop continues.
  - An alert that cannot be written does not lose the other alerts from the same message.
- **Whole app:** cancelling shuts everything down cleanly and returns the totals, and a producer or a consumer that fails stops the app and surfaces the error.

## Scaling

One consumer is plenty for this load, and for far more. Measured on one machine, the single consumer handles about 500,000 readings a second with a 99th percentile wait near one millisecond, and Postgres storage keeps up to about 50,000 rows a second with nothing lost. [docs/performance.md](docs/performance.md) has the numbers, how they were measured, and the bottleneck the measuring found.

To go further, partition by device id: one channel and one detector per partition. Each device's order is preserved and the detector stays lock free.

## How AI tools were used

This project was built with Claude Code, guided by the rules in `CLAUDE.md`.

- **Planning.** The requirements, architecture, and task list were drafted with the assistant before any code was written. A second assistant session reviewed that plan independently, and the two reviews were compared before decisions were made.
- **Building.** Each task group in `Tasks.md` was built on its own branch and merged through a pull request. Tests were written first and watched failing before the code that makes them pass.
- **Reviewing.** A separate assistant session with no knowledge of how the code was written reviewed the finished code. It confirmed the shutdown path and found one real weakness: a device task that failed would go unnoticed until Ctrl+C. That was fixed with a failing test first. A later review pass found two more: one alert that could not be written lost the other alerts from the same message, and silence was measured with the time of day, which can jump. Both were fixed the same way.
- **What was rejected or changed along the way:**
  - A first draft of the context file assumed a production system with a database, a message broker, authentication, and layered services. It was thrown away and rewritten for a single-process app.
  - A suggestion to make producers wait when the channel is full (`Wait` mode) was rejected, because the goal is that a slow consumer never stalls a device.
  - A planned test that asserted "all 5,000 readings processed" against a 1,000 slot drop-oldest channel would have failed intermittently. It was replaced by two tests with exact expected results.
  - A counter for sequence gaps that nothing read was removed.
  - A fake delay source for the simulator loop was replaced by pulling the logic into two methods that never wait.
  - The test template's unused code coverage package was removed.
- **Guardrails that mattered.** The context file tells the assistant not to add locks, `ConcurrentDictionary`, `Task.Run` wrappers, a dependency injection container, or extra interfaces, because the single-consumer design makes them unnecessary.
