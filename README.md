# Pump Telemetry Monitor

[![CI](https://github.com/andypnguyen11-gif/pump-telemetry-monitor/actions/workflows/ci.yml/badge.svg)](https://github.com/andypnguyen11-gif/pump-telemetry-monitor/actions/workflows/ci.yml)

**Live demo: https://app-production-5811538c.up.railway.app**

A telemetry monitor for four pumps. It raises an alert when a reading looks abnormal:

- pressure above a threshold
- a sequence number that arrives out of order
- a device that has been silent for more than 5 seconds
- vibration or bearing temperature past a warning or a critical limit, or flow that has collapsed
- a value that is rising fast enough to pass its limit within 15 seconds

![The live page: a bar with the run state and the active alert count, the pump hall in 3D, then the pumps on the left, the channel and consumer in the middle, active alerts and detector state on the right](docs/images/dashboard.png)

![The Operations view: the alert scorecard, each pump's headroom to its limits, and a chart of every measurement with its limits drawn across it](docs/images/operations.png)

It started as a small console app whose interesting part is the concurrency: several producers, one bounded channel, one consumer, and a clean shutdown. That core is still here and still has no database, network, or settings. Around it is a host that turns it into a deployed service, added without changing how the core works.

## What is in here

| Part | What it does |
|---|---|
| **Core** (`src/PumpTelemetry`) | The pipeline: simulated pumps, a bounded channel, a single consumer, the alert detector. Runs by itself as a console app |
| **Pump model** (`src/PumpTelemetry/Simulation`) | Each pump reports pressure, flow, vibration, bearing temperature, and motor current from a small model of a centrifugal pump, and can be given a machine fault that unfolds over time |
| **Host** (`src/PumpTelemetry.Dashboard`) | Runs the same pipeline behind a web server, streams what it does to a browser, and plugs in everything below |
| **Page** (`ui/`) | A React page with two views. **Pipeline** shows the pipeline working, with controls to inject faults, slow or pause the consumer, and stop the run, under the pump hall in 3D (Three.js), where each pump is moved by its own readings. **Operations** shows the pumps and the alerting over time: a chart of every measurement with its limits and alerts, how close each pump is to a limit, and a scorecard of how well the alerts did |
| **Storage** | Readings and alerts in Postgres, written in batches from a queue of its own so the database can never slow an alert |
| **Metrics** | OpenTelemetry metrics sent to Prometheus, with a Grafana dashboard. Three kinds: how the pipeline is keeping up, what the pumps are reading, and how well the alerting works (did a trend warning come true, how much notice did it give, how long did an alert wait for an operator) |
| **MQTT ingest** (`src/PumpTelemetry.Mqtt`, `src/PumpTelemetry.Devices`) | The pumps as a separate process that publishes through a broker, the way field devices report |
| **Load test** (`src/PumpTelemetry.LoadTest`) | Drives the real pipeline and measures it. See [docs/performance.md](docs/performance.md) |
| **CI** | GitHub Actions builds, checks formatting, runs every test, and builds the container images on each pull request |

Some numbers, from one machine ([how they were measured](docs/performance.md)):

- The single consumer handles about **500,000 readings a second** with 0.1% dropped and a 99th percentile wait of **1 ms**
- Postgres storage keeps up to about **50,000 rows a second** with nothing lost
- **500 automated tests**: 312 unit tests that never sleep, 17 integration tests against a real Postgres and a real MQTT broker, and 171 for the page. Ten more drive the real page in a browser

## Run it

### Everything, in containers

Needs only Docker.

```bash
docker compose up --build
```

| Address | What it is |
|---|---|
| http://localhost:8080 | The live page |
| http://localhost:3001 | A Grafana dashboard: throughput, alerts, drops, channel depth and wait, rows stored |
| http://localhost:9090 | Prometheus, which receives the metrics over OTLP |

Six containers start: the app, the four pumps as their own process, an MQTT broker (Mosquitto), Postgres, Prometheus, and Grafana. Things to try:

- `docker compose stop devices`: all four pumps raise a silence alert within about six seconds
- `docker compose stop postgres`: alerts keep flowing and nothing slows down. The page counts the rows it could not store, and storing resumes when the database returns
- [docs/learning-ui.md](docs/learning-ui.md) describes the page and what to try on it

### Only the core

Needs the .NET 10 SDK.

```bash
dotnet run --project src/PumpTelemetry
```

These three alert types appear within about 30 seconds. The others need a machine fault, which the page can start. Press Ctrl+C to stop.

```text
Pump Telemetry Monitor: 4 devices running. Press Ctrl+C to stop.
23:34:10.174  PressureHigh     P-101B  pressure 130.0 psi is above 100.0
23:34:12.071  OutOfOrder       P-201  sequence 20 arrived after 21
23:34:19.570  DeviceSilent     P-301  no reading for 6.0 s
Stopped. Readings processed: 352, alerts raised: 12, readings dropped: 0, messages failed: 0.
```

Times are UTC. The devices carry plant tags: `P-101A` and `P-101B` are the raw water intake pair, `P-201` is the filter feed pump, and `P-301` is the high service pump. `P-101A` is healthy; the other three each have one fault switched on in `Program.cs`.

### The tests

```bash
dotnet test                              # all of them; the integration tests need Docker running
dotnet test tests/PumpTelemetry.Tests    # only the ones that need no Docker
cd ui && npm install && npm test         # the page
cd ui && npm run e2e                     # the page in a real browser, against a running host
```

## How the host extends the core

The core exposes three hooks, and everything the host adds goes through one of them. The detector, the channel, and the consumer loop did not change to make room for a database, a broker, or metrics.

| Hook | What plugs into it |
|---|---|
| `IPipelineObserver` (told about each handled message) | The browser event stream, the storage writer, the metrics, the alert scorecard |
| `TelemetryProducer` (anything that writes readings to the channel) | The simulators, or the MQTT subscriber |
| `IAlertSink` (where alerts are written) | The console, or a list in tests |

Three rules keep the additions from weakening the design:

- **The pipeline never waits for the outside world.** The storage writer has its own bounded queue and its own loop. A slow or unreachable database costs stored rows, which are counted, but never slows the consumer or holds back an alert.
- **Writes are safe to repeat.** A reading is keyed on device, time, and sequence number, so a retried batch is stored once. MQTT delivery is at least once, so a duplicate can arrive: the detector reports it as out of order and storage keeps one copy.
- **Everything is optional.** With no environment variables set, the host simulates the pumps in process and stores nothing. Each of `DATABASE_URL`, `INGEST=mqtt`, `OTEL_EXPORTER_OTLP_METRICS_ENDPOINT`, and `DEMO_MODE=true` switches one thing on.

The public demo runs on Railway as the app container plus Railway's Postgres, with `DEMO_MODE=true`. One session is shared by every visitor, so in that mode the host undoes what a visitor leaves behind (a pause after 30 seconds, a stop after 15) and rate limits the controls. Its configuration is in `.railway/railway.ts`.

## The core pipeline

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

`Architecture.md` has the system view, the full component diagram, and the shutdown order.

## The pumps

A pump is not a random number. `PumpModel` works out what a centrifugal pump's instruments would read from two curves: what the pump can deliver, and what the piping needs. The pump runs where they meet. Close the discharge valve and it climbs its curve: pressure rises while flow and motor current fall. `DeviceSimulator` adds a little seeded sensor noise on top.

Four machine faults can be started on any pump. Each unfolds over time and then clears:

| Fault | What the instruments show |
|---|---|
| Bearing wear | Vibration grows first and keeps growing. Bearing temperature follows, and the pump trips at 100 °C |
| Cavitation | Pressure and flow sag and turn erratic, and vibration rises |
| Blocked discharge | Pressure climbs past the alert threshold toward shutoff while flow collapses, and the pump trips |
| Dry run | Pressure and flow fall to nothing, the motor draws far less than usual, and the bearing heats until the pump trips |

A real fault of this kind takes hours to weeks. Here each one is squeezed into under a minute so it can be watched. The model is pure functions with no noise and no clock, so every test of it has one exact answer.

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
- **Limit alerts are states.** Vibration, bearing temperature, and low flow raise one alert when a level is entered and no more while the value stays there, the way a plant alarm does. The alert clears when the value comes back through its limit by 10%, so a value hovering at a limit does not alert over and over. Pressure keeps its original rule and alerts on every reading above the threshold.
- **Trend warning:** for pressure, vibration, and bearing temperature the detector keeps a smoothed value and a smoothed rate of change. When a rising value is on course to pass its limit within 15 seconds it raises one warning, and it is armed again once the value stops rising. A reading at or past the limit is left out, so a single spike is not taken for a climb. In a bearing failure the vibration warning arrives about 8 seconds before the critical limit, and in a blocked discharge the pressure warning arrives about 10 seconds before the first high pressure alert.
- **Severity:** every alert is a warning or critical.
- **Active alerts and acknowledge:** the detector reports which conditions hold right now. Acknowledging one is an operator's act, so the host remembers it, and forgets it when the condition clears.
- **Silence:** measured from when the app received the last reading, not from the device's own clock. Readings and ticks are stamped when they are written to the channel, and the quiet time is the gap between those two stamps. A consumer that falls behind, for example while console output is paused, therefore cannot make a sending device look silent or hide a silent one. The quiet time is elapsed time from a monotonic timestamp, so a correction to the system clock cannot fake a silence or hide a real one. A device alerts once per outage and the alert resets when it sends again.

## Known limitations

- A device that never sends a first reading is not tracked, so it never raises a silence alert. Registering the expected device ids at startup would fix this.
- Silence is checked once per second, so an alert can arrive up to a second after the 5 second mark.
- Readings can be dropped under sustained overload. They are counted, not recovered.
- Thresholds and device profiles are set in code.
- The pump model is a teaching model. Its curves have the right shape, but its constants are chosen to be watchable and are not fitted to a real pump.
- The host runs one pipeline in one process. Two copies of it would each raise their own alerts, so it cannot yet be scaled out behind a load balancer.
- The MQTT broker in Compose accepts anyone, and the public demo's controls are open to anyone. Both are right for a demo and wrong for production, which would need authentication.
- Detector state lives in memory. A restart forgets the highest sequence number seen for each device and any silence in progress.

## Tests

312 unit tests run in about a second, and none of them sleeps to wait for a result. 17 integration tests run the SQL against a real Postgres and the MQTT code against a real broker, both started by Testcontainers. 171 more cover the page's state logic, what the status bar says, the rules that turn a reading into what the 3D view draws, and the arithmetic behind the trend charts. Ten browser tests (Playwright) drive the real page against a running host, including the public demo.

- **Detector:** pressure boundaries, ordering, duplicates, gaps, independent devices, silence, a consumer that falls behind, and alert text that stays the same under a different culture. Each limit alert at its boundary, its clear margin, and its escalation. The trend warning's exact projection, and the cases that must not raise one: a steady value, a single spike, and a pump restarting.
- **Machine faults end to end:** each fault runs from a seeded simulator through the detector and must raise one exact sequence of alerts, and a healthy pump must raise none in 5,000 readings. Silence tests use `FakeTimeProvider` to move the clock, and a small test clock to step the time of day on its own.
- **Pump model:** each machine fault at fixed moments, with one exact answer each, because the model has no noise and no clock.
- **Simulator:** the logic lives in `NextReading()`, `NextMessage()`, and `NextDelay()`, which never wait, so tests call them directly: sequence numbers, each fault, a machine fault starting and ending on time, delay ranges, and repeatability from a seed.
- **Pipeline:**
  - Ordering under load: 5 producers write 1,000 readings each in parallel; exactly 5,000 are processed with no out-of-order alerts.
  - Drop accounting: 25 readings into a channel of 10 before the consumer starts; exactly 15 are dropped and the newest 10 are processed.
  - Drain: readings still buffered when the writer completes are all processed.
  - A failing message is counted and the loop continues.
  - An alert that cannot be written does not lose the other alerts from the same message.
- **Host:** acknowledging an alert and forgetting that when it clears; the storage writer's batching, retries, and drops, with a delegate standing in for the database; the metrics, read back through a `MeterListener`; settings; the demo guard at each time boundary; and the real web host started on a free port.
- **Alerting metrics:** a trend warning that comes true, one that does not, the exact notice it gave, the time to acknowledge, and how long a condition lasted, each with one exact answer. One test runs the real detector to check the two agree on which warning belongs to which alert.
- **Trend charts:** thinning readings into points that keep the worst value, merging stored history with live readings, gaps in a line, and the scales.
- **Browser:** both views open, every pump has its charts, a time span can be chosen, a chart reads out a value, and a bearing fault ends up warned of, alerted on, marked on its chart, and counted in the scorecard. `cd ui && npm run e2e` runs them against a local host, and `BASE_URL=https://... npm run e2e` against a deployed one.
- **Integration:** round trips, the history query, duplicate and overlapping batches, retention, an unreachable database, readings and fault requests through a real broker, and a bad payload being skipped.
- **Whole app:** cancelling shuts everything down cleanly and returns the totals, and a producer or a consumer that fails stops the app and surfaces the error.

## Scaling

One consumer is plenty for this load, and for far more. Measured on one machine, the single consumer handles about 500,000 readings a second with a 99th percentile wait near one millisecond, and Postgres storage keeps up to about 50,000 rows a second with nothing lost. [docs/performance.md](docs/performance.md) has the numbers, how they were measured, and the bottleneck the measuring found.

To go further, partition by device id: one channel and one detector per partition. Each device's order is preserved and the detector stays lock free.

## Design decisions

Built with Claude Code, guided by the rules in `CLAUDE.md`. These are the choices that shaped it, including the ones that were turned down.

- **Producers never wait.** Making producers wait when the channel is full (`Wait` mode) was rejected, because a slow consumer must never stall a device. The channel drops its oldest reading and counts it.
- **Measure, then trust.** The load test was written to get real numbers, and its first run exposed a bottleneck in the storage writer that the unit tests had not. The fix began with a failing test.
- **Review with fresh eyes.** Reviews of the finished code by someone with no knowledge of how it was written found three real weaknesses: a device task that failed went unnoticed until Ctrl+C, one alert that could not be written lost the other alerts from the same message, and silence was measured with the time of day, which can jump. Each was fixed starting from a failing test.
- **Exact tests over plausible ones.** A test that asserted "all 5,000 readings processed" against a 1,000 slot drop-oldest channel would have failed now and then. It became two tests with exact expected results.
- **No code without a reader.** A counter for sequence gaps that nothing read was removed, and so was an unused code coverage package.
- **Logic that never waits.** A fake delay source for the simulator loop was replaced by pulling the logic into methods that never wait, which tests call directly.
- **The host is where the outside world lives.** A database, a broker, metrics, and a web page were all added without changing the channel, the consumer, or the detector. The core still has no locks, no `ConcurrentDictionary`, no `Task.Run` wrappers, no dependency injection container, and no interface without a reason.
