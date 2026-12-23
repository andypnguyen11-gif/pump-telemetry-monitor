# Tasks

Checklist for building Pump Telemetry Monitor, grouped by pull request. Each PR is small, leaves `main` building and passing tests, and can be reviewed on its own. Tick the PR box in the overview when it is merged.

Conventions used below:

- **Create** means a new file added in that PR.
- **Edit** means a file that already exists.
- Every PR ends with the same check: `dotnet build` has no warnings and `dotnet test` passes.

## File structure

```text
pump-telemetry-monitor/
├── .gitignore
├── README.md
├── Architecture.md
├── Tasks.md
├── CLAUDE.md                          (AI context file)
├── PumpTelemetry.slnx                 (or .sln, whichever the SDK generates)
├── src/
│   └── PumpTelemetry/
│       ├── PumpTelemetry.csproj
│       ├── Program.cs
│       ├── Models/
│       │   ├── TelemetryReading.cs
│       │   ├── TelemetryMessage.cs
│       │   └── Alert.cs
│       ├── Alerts/
│       │   ├── AlertOptions.cs
│       │   ├── AlertDetector.cs
│       │   ├── IAlertSink.cs
│       │   └── ConsoleAlertSink.cs
│       ├── Simulation/
│       │   ├── DeviceProfile.cs
│       │   └── DeviceSimulator.cs
│       └── Pipeline/
│           ├── TelemetryPipeline.cs
│           ├── SilenceWatchdog.cs
│           └── PipelineStats.cs
└── tests/
    └── PumpTelemetry.Tests/
        ├── PumpTelemetry.Tests.csproj
        ├── AlertDetectorTests.cs
        ├── ConsoleAlertSinkTests.cs
        ├── DeviceSimulatorTests.cs
        ├── ProgramTests.cs
        ├── TelemetryPipelineTests.cs
        └── CollectingAlertSink.cs
```

## PR overview

- [x] PR 1: Project scaffold
- [x] PR 2: Models and reading-based alerts
- [x] PR 3: Silence detection with an injectable clock
- [x] PR 4: Device simulator with fault injection
- [x] PR 5: Channel pipeline, watchdog, and pipeline tests
- [x] PR 6: Program wiring, console output, and graceful shutdown
- [x] PR 7: README and cleanup
- [x] PR 8: Review fixes
- [x] PR 9: Second review fixes
- [x] PR 10: Silence measured between receive stamps

Beyond the core (each is described under "Beyond the core" at the end):

- [x] PR 11: Learning UI and dashboard host
- [x] PR 12: CI with GitHub Actions
- [x] PR 13: Container image and Compose
- [x] PR 14: Postgres storage
- [x] PR 15: Metrics and Grafana
- [x] PR 16: MQTT ingest
- [x] PR 17: Load test and performance numbers
- [x] PR 18: Demo mode and narrow screen layout
- [x] PR 19: Railway deployment and documentation
- [x] PR 20: Pump model, machine faults, and plant tags
- [x] PR 21: Alert severity, limit alerts, trend warnings, and acknowledge
- [x] PR 22: The plant in 3D
- [x] PR 23: Operations view and the metrics behind it

## PR 1: Project scaffold

Branch: `chore/scaffold`

Goal: an empty solution that builds and runs one placeholder test, so every later PR has a green baseline.

- [x] Create the GitHub repository with a neutral name and description
- [x] Add the gitignore, this task list, the architecture notes, and the AI context file
- [x] Create the solution file
  - Create: `PumpTelemetry.slnx`
- [x] Create the console project targeting .NET 10 with nullable enabled and warnings as errors
  - Create: `src/PumpTelemetry/PumpTelemetry.csproj`
  - Create: `src/PumpTelemetry/Program.cs` (placeholder that prints one line)
- [x] Create the xUnit test project and reference the console project
  - Create: `tests/PumpTelemetry.Tests/PumpTelemetry.Tests.csproj`
  - Create: `tests/PumpTelemetry.Tests/PlaceholderTests.cs` (one passing test, removed in PR 2)
- [x] Add both projects to the solution
  - Edit: `PumpTelemetry.slnx`
- [x] Add a one-line README stub
  - Create: `README.md`

Done when: `dotnet build` and `dotnet test` both succeed from a fresh clone.

## PR 2: Models and reading-based alerts

Branch: `feat/alert-detector`

Goal: the core rules for pressure and ordering, as a plain synchronous class with no concurrency.

- [x] Define the reading record: DeviceId, Timestamp, Pressure, Temperature, SequenceNumber
  - Create: `src/PumpTelemetry/Models/TelemetryReading.cs`
- [x] Define the channel message type: either a reading or a tick
  - Create: `src/PumpTelemetry/Models/TelemetryMessage.cs`
- [x] Define the alert record and alert type enum (PressureHigh, OutOfOrder, DeviceSilent)
  - Create: `src/PumpTelemetry/Models/Alert.cs`
- [x] Define alert settings: pressure threshold (default 100) and silence timeout (default 5 seconds)
  - Create: `src/PumpTelemetry/Alerts/AlertOptions.cs`
- [x] Implement `AlertDetector.Process(reading)` returning zero or more alerts
  - Create: `src/PumpTelemetry/Alerts/AlertDetector.cs`
  - [x] Pressure above threshold raises PressureHigh
  - [x] Sequence number at or below the highest seen for that device raises OutOfOrder
  - [x] The highest sequence number seen never moves backwards
  - [x] A gap does not alert and is not tracked
  - [x] State is tracked per device in a plain dictionary
- [x] Unit tests
  - Create: `tests/PumpTelemetry.Tests/AlertDetectorTests.cs`
  - Delete: `tests/PumpTelemetry.Tests/PlaceholderTests.cs`
  - [x] Pressure above threshold alerts
  - [x] Pressure at or below threshold does not alert
  - [x] In-order readings do not alert
  - [x] Lower sequence number alerts
  - [x] Duplicate sequence number alerts
  - [x] A gap does not alert
  - [x] After a late reading (2, 10, 3), the next in-order reading (11) does not alert and a stale one (4) does
  - [x] Two devices keep independent sequence state
  - [x] The pressure threshold comes from `AlertOptions`
  - [x] One reading can raise both a pressure and an out-of-order alert

Done when: all detector tests pass and the detector has no reference to tasks, channels, or the console.

## PR 3: Silence detection with an injectable clock

Branch: `feat/silence-detection`

Goal: detect a device that has stopped sending, tested with a fake clock so no test waits in real time.

- [x] Add the fake clock test package (`Microsoft.Extensions.TimeProvider.Testing`)
  - Edit: `tests/PumpTelemetry.Tests/PumpTelemetry.Tests.csproj`
- [x] Inject `TimeProvider` into the detector and record last seen time per device on each reading
  - Edit: `src/PumpTelemetry/Alerts/AlertDetector.cs`
- [x] Implement `AlertDetector.CheckSilence()` returning DeviceSilent alerts
  - Edit: `src/PumpTelemetry/Alerts/AlertDetector.cs`
  - [x] Alert when a device has been quiet for more than the timeout
  - [x] Alert once per silent episode, not on every check
  - [x] Reset when the device sends again
  - [x] A device that has never sent a reading is not tracked (known limitation, noted in the README)
- [x] Unit tests using `FakeTimeProvider`
  - Edit: `tests/PumpTelemetry.Tests/AlertDetectorTests.cs`
  - [x] No alert at exactly 5 seconds
  - [x] One alert after 5.1 seconds
  - [x] No second alert on the next check
  - [x] Alerts again after the device recovers and goes quiet a second time
  - [x] Only the silent device alerts when others are still sending
  - [x] A reading before the timeout restarts the silence clock
  - [x] Silence uses receive time, not the device timestamp
  - [x] A device that has never sent a reading is not tracked

Done when: silence tests pass with zero real delays.

## PR 4: Device simulator with fault injection

Branch: `feat/device-simulator`

Goal: simulated devices that emit readings on their own schedule and can misbehave on demand.

- [x] Define a device profile: device id, random seed, normal pressure and temperature ranges, and optional faults (pressure spike, sequence swap, silent period)
  - Create: `src/PumpTelemetry/Simulation/DeviceProfile.cs`
- [x] Implement the simulator
  - Create: `src/PumpTelemetry/Simulation/DeviceSimulator.cs`
  - [x] `NextReading()` builds the next reading with no waiting and no I/O, and applies the configured faults
  - [x] `NextDelay()` returns the wait before the next reading: 100 to 500 ms, or the silent period when that fault is due
  - [x] Uses its own seeded `Random` instance
  - [x] Increments the sequence number per reading
  - [x] `RunAsync` is a thin loop: write `NextReading()` to the `ChannelWriter<TelemetryMessage>`, then `Task.Delay(NextDelay(), timeProvider, token)`
  - [x] Exits quietly when the cancellation token fires
- [x] Unit tests on `NextReading()` and `NextDelay()`, plus one loop test for cancellation
  - Create: `tests/PumpTelemetry.Tests/DeviceSimulatorTests.cs`
  - [x] Sequence numbers increase by one with no faults configured
  - [x] A sequence swap fault produces exactly one out-of-order pair
  - [x] A pressure spike fault produces a reading above the threshold at the configured point
  - [x] Delays stay within 100 to 500 ms, except the configured silent period
  - [x] The same seed produces the same readings
  - [x] The swap fault raises exactly one OutOfOrder alert in the detector
  - [x] `RunAsync` writes readings and stops without throwing when cancelled (waits on the first reading, not on a delay)

Done when: simulator tests pass and a simulator can be cancelled without throwing.

## PR 5: Channel pipeline, watchdog, and pipeline tests

Branch: `feat/pipeline`

Goal: connect producers to the detector through one channel and one consumer, and prove it under parallel load.

- [x] Define the alert output contract
  - Create: `src/PumpTelemetry/Alerts/IAlertSink.cs`
- [x] Define counters for readings processed, alerts raised, readings dropped, and messages that failed
  - Create: `src/PumpTelemetry/Pipeline/PipelineStats.cs`
  - [x] The dropped counter uses `Interlocked`, because the drop callback runs on producer threads
- [x] Implement the pipeline
  - Create: `src/PumpTelemetry/Pipeline/TelemetryPipeline.cs`
  - [x] Bounded channel, single reader, DropOldest, capacity as a constructor parameter (default 1,000)
  - [x] Drop callback counts dropped readings only, not dropped ticks
  - [x] Consumer loop reads until the channel completes, with no cancellation token on the read
  - [x] Readings go to `Process`, ticks go to `CheckSilence`
  - [x] Each alert goes to the sink
  - [x] Per-message try/catch so one bad message cannot end the loop; failures are counted and written to stderr
- [x] Implement the watchdog that writes a tick at a fixed interval (1 second in the app, passed in so a test can use a short one)
  - Create: `src/PumpTelemetry/Pipeline/SilenceWatchdog.cs`
- [x] Add a sink for tests that stores alerts in a list
  - Create: `tests/PumpTelemetry.Tests/CollectingAlertSink.cs`
- [x] Pipeline tests
  - Create: `tests/PumpTelemetry.Tests/TelemetryPipelineTests.cs`
  - [x] Ordering under load: capacity 5,000; 5 producers each write 1,000 in-order readings in parallel; exactly 5,000 are processed with zero OutOfOrder alerts and zero drops
  - [x] Drop accounting: capacity 10; write 25 readings before the consumer starts; exactly 15 are counted as dropped and the newest 10 are processed
  - [x] Dropped ticks are not counted as dropped readings
  - [x] Drain: complete the writer with readings still buffered; every buffered reading is processed before the consumer ends
  - [x] A tick after a quiet period produces a DeviceSilent alert through the sink
  - [x] A message that fails is counted and does not stop the consumer
  - [x] The watchdog writes ticks and stops without throwing when cancelled
  - [x] Tests wait on the consumer task with a timeout, never on a fixed delay

Done when: pipeline tests pass 20 runs in a row.

## PR 6: Program wiring, console output, and graceful shutdown

Branch: `feat/console-app`

Goal: a runnable demo that shows all three alerts within about 30 seconds and exits cleanly on Ctrl+C.

- [x] Implement the console sink: one line per alert with time, device, type, and triggering value, colored by type
  - Create: `src/PumpTelemetry/Alerts/ConsoleAlertSink.cs`
  - Create: `tests/PumpTelemetry.Tests/ConsoleAlertSinkTests.cs` (line format)
- [x] Wire everything together
  - Edit: `src/PumpTelemetry/Program.cs`
  - [x] Define 4 device profiles: one healthy, one with pressure spikes, one with a sequence swap, one that goes silent for 7 seconds
  - [x] Start the pipeline consumer, the watchdog, and one task per device
  - [x] Handle `Console.CancelKeyPress` with `e.Cancel = true` and cancel the shared token
  - [x] Shutdown order: await producers and watchdog, complete the writer, await the consumer
  - [x] A producer that fails triggers the same shutdown and its error is surfaced (`tests/PumpTelemetry.Tests/ProgramTests.cs`)
  - [x] Print a summary line with readings processed, alerts raised, readings dropped, and messages failed
- [x] Manual check
  - [x] All three alert types appear within 30 seconds
  - [x] The silence alert prints once and clears when the device returns
  - [x] Ctrl+C exits with code 0, no stack trace, and a summary

Done when: the manual check passes twice in a row with the same output shape.

## PR 7: README and cleanup

Branch: `docs/readme`

Goal: a repository that a new reader can understand and run in a few minutes.

- [x] Write the README (one page)
  - Edit: `README.md`
  - [x] What it does and how to run and test it
  - [x] Architecture: producers, channel, single consumer, detector, sink
  - [x] Concurrency approach: why one consumer, why a bounded channel with DropOldest, why ticks go through the channel, shutdown order
  - [x] Behavior decisions: highest sequence seen, duplicates, gaps, one silence alert per episode
  - [x] Known limitations: a device that never sends is not tracked; readings can be dropped under sustained overload and are counted
  - [x] Design decisions: what was chosen, what was rejected, and why
  - [x] How it would scale: partition by DeviceId
- [x] Bring the AI context file and architecture notes in line with the final code
  - Edit: `CLAUDE.md`
  - Edit: `Architecture.md`
- [x] Final cleanup pass
  - Edit: any file under `src/` and `tests/` as needed
  - [x] Remove unused usings, dead code, and leftover comments
  - [x] Confirm naming is consistent across files
  - [x] Confirm the build has zero warnings
- [x] Tick completed items in this file
  - Edit: `Tasks.md`
- [x] Fresh clone check: clone to a new folder, then `dotnet run --project src/PumpTelemetry` and `dotnet test`

Done when: the fresh clone check passes and every box above is ticked.

## PR 8: Review fixes

Branch: `fix/alert-delivery-and-silence-clock`

Goal: fix two weaknesses found by a review of the finished code, each starting with a failing test.

- [x] One alert that cannot be written no longer loses the other alerts from the same message
  - Edit: `src/PumpTelemetry/Pipeline/TelemetryPipeline.cs`
  - Edit: `tests/PumpTelemetry.Tests/TelemetryPipelineTests.cs`
  - [x] Each alert is written on its own, and the message is counted as failed once
- [x] Silence is measured as elapsed time, not as a difference between two times of day
  - Edit: `src/PumpTelemetry/Alerts/AlertDetector.cs`
  - Edit: `tests/PumpTelemetry.Tests/AlertDetectorTests.cs`
  - [x] The system clock jumping forward does not make a sending device look silent
  - [x] The system clock jumping back does not hide a silent device
- [x] Bring the README, the architecture notes, and the AI context file in line
  - Edit: `README.md`
  - Edit: `Architecture.md`
  - Edit: `CLAUDE.md`

Done when: the three new tests pass and every earlier test still passes unchanged.

## PR 9: Second review fixes

Branch: `fix/invariant-alert-text-and-consumer-failure`

Goal: fix two edge cases found by a second review, each starting with a failing test.

- [x] Alert text no longer depends on the machine's regional settings
  - Edit: `src/PumpTelemetry/Alerts/AlertDetector.cs`
  - Edit: `tests/PumpTelemetry.Tests/AlertDetectorTests.cs`
  - [x] Pressure and silence details use the invariant culture
- [x] A consumer that fails stops the app instead of going unnoticed
  - Edit: `src/PumpTelemetry/Program.cs`
  - Edit: `tests/PumpTelemetry.Tests/ProgramTests.cs`
  - [x] The consumer is watched alongside the producers, and its failure is surfaced after shutdown
- [x] Bring the README, the architecture notes, and the AI context file in line
  - Edit: `README.md`
  - Edit: `Architecture.md`
  - Edit: `CLAUDE.md`

Done when: the three new tests pass and every earlier test still passes unchanged.

## PR 10: Silence measured between receive stamps

Branch: `fix/silence-from-receive-time`

Goal: a consumer that falls behind, for example while console output is paused, can no longer raise a false silence alert or hide a real one.

- [x] Readings and ticks carry the monotonic timestamp taken when they were written to the channel
  - Edit: `src/PumpTelemetry/Models/TelemetryMessage.cs`
  - Edit: `src/PumpTelemetry/Simulation/DeviceSimulator.cs` (`NextMessage()` stamps the reading)
  - Edit: `src/PumpTelemetry/Pipeline/SilenceWatchdog.cs`
- [x] The detector measures silence between those two stamps, not from when the consumer handled the reading
  - Edit: `src/PumpTelemetry/Alerts/AlertDetector.cs`
  - Edit: `src/PumpTelemetry/Pipeline/TelemetryPipeline.cs`
- [x] Tests
  - Edit: `tests/PumpTelemetry.Tests/AlertDetectorTests.cs`
  - Edit: `tests/PumpTelemetry.Tests/DeviceSimulatorTests.cs`
  - Edit: `tests/PumpTelemetry.Tests/TelemetryPipelineTests.cs`
  - [x] A tick that waited in the channel does not make a sending device look silent
  - [x] A reading and a tick that both waited still raise the alert for a device that was silent
  - [x] `NextMessage()` stamps the reading with the time it was received
  - [x] The pipeline passes both stamps to the detector
- [x] Bring the README, the architecture notes, and the AI context file in line
  - Edit: `README.md`
  - Edit: `Architecture.md`
  - Edit: `CLAUDE.md`

Done when: the new tests pass and every earlier test still passes.

## Beyond the core

PRs 1 to 10 built the core console app. The PRs below turned it into a deployed service. The file structure at the top of this document describes the core only; `README.md` and `Architecture.md` describe the whole.

One rule held for all of them: the core keeps its rule of no database, network, or settings, and everything new is an adapter in a host project.

- [x] **PR 11: Learning UI and dashboard host.** `src/PumpTelemetry.Dashboard` runs the pipeline behind a web server and streams events to a React page in `ui/`. The core gained an optional observer, a snapshot of detector state, shutdown step reporting, and one-off fault requests.
- [x] **PR 12: CI.** `.github/workflows/ci.yml` builds, checks formatting, runs the .NET and UI tests, and builds the container images.
- [x] **PR 13: Container image and Compose.** `Dockerfile`, `compose.yaml`, `HostSettings` (reads `PORT`), `/healthz`, and a probe mode for the container health check.
- [x] **PR 14: Postgres storage.** `Storage/TelemetryStore`, `StorageWriter`, `RetentionJob`, and `tests/PumpTelemetry.IntegrationTests` with Testcontainers. The page shows stored alert history and a Storage panel.
- [x] **PR 15: Metrics.** `Metrics/PipelineMetrics`, OTLP export, and Prometheus and Grafana in Compose with a provisioned dashboard under `ops/`.
- [x] **PR 16: MQTT ingest.** The core accepts any `TelemetryProducer`. `src/PumpTelemetry.Mqtt` holds the contract, subscriber, and publisher; `src/PumpTelemetry.Devices` runs the pumps as their own process; `IReadingSource` lets the session use either source.
- [x] **PR 17: Load test.** `src/PumpTelemetry.LoadTest` and `docs/performance.md`. Its first run found the storage writer lingering with a full batch waiting, which was fixed starting from a failing test.
- [x] **PR 18: Demo mode.** `DemoGuard`, a rate limit on the controls, a notice on the page, and a one column layout for narrow screens.
- [x] **PR 19: Deployment and documentation.** `.railway/railway.ts`, the live link, and this pass over the documents.

- [x] **PR 20: Pump model, machine faults, and plant tags.** `Simulation/PumpModel` and `PumpSpec`. A reading gains flow, vibration, and motor current. Four machine faults (bearing wear, cavitation, blocked discharge, dry run) are requested like a spike and unfold over time. The devices are renamed to plant tags with display names. The MQTT payload, the `readings` table, the host's events, and the pump cards carry the new values. Design: `docs/superpowers/specs/2026-12-22-realistic-plant-design.md`.
- [x] **PR 21: Alert severity, limit alerts, trend warnings, and acknowledge.** `Alert` gains a severity. `Alerts/LimitState` and `Alerts/Trend` give the detector three limit alerts that behave as states (`VibrationHigh`, `TemperatureHigh`, `FlowLow`) and a `TrendWarning` for a value on course to pass its limit. `AlertDetector.ActiveAlerts` reports what holds now, and the host's `AlertAcknowledgements` and `POST /api/alerts/{deviceId}/{type}/ack` let an operator acknowledge it. The `alerts` table gains `severity`, and the page gains an Active alerts panel.
- [x] **PR 22: The plant in 3D.** `ui/src/plant`: `visuals.ts` (pure, tested) turns a reading and the active alerts into what to draw, `PlantScene.ts` draws it with Three.js, and `PlantView.tsx` puts it at the top of the page as a lazy chunk. Honors reduced motion and falls back to a note without WebGL.
- [x] **PR 23: Operations view and the metrics behind it.** `Metrics/PlantMetrics` (each pump's last reading and its headroom as gauges) and `Metrics/AlertInsights` (whether a trend warning came true and how much notice it gave, time to acknowledge, how long a condition lasted). `GET /api/insights`, `GET /api/history` (stored readings thinned to about 240 points a pump, keeping the worst value of each stretch), and the detector's limits in `GET /api/state`. `ui/src/operations`: a second view with a scorecard, a headroom table, and a chart of every measurement of every pump. New Grafana panels, and browser tests in `ui/e2e`. Design: `docs/superpowers/specs/2026-12-22-operations-view-design.md`.
- [x] **PR 24: A clearer, calmer page.** A bar that stays at the top with the run state and the active alert count (`ui/src/status.ts`, pure and tested, and `components/StatusBar.tsx`). Pump cards say Normal, Warning, or Critical and group their fault buttons. New colors, spacing, and type for both color schemes, with the status colors kept for states. The explanation panel takes and returns the keyboard and closes on Escape. Four more browser tests in `ui/e2e/page.spec.ts`.
- [x] **PR 25: Chart tooltips.** Pointing at a trend chart opens a tooltip with the time, the value, its distance to each limit, and the alerts raised then. `limitNote`, `alertsNear`, and `countByType` in `ui/src/operations/chart.ts` work out what it says and are pure and tested.

Done when, for each: `dotnet build` has no warnings, `dotnet test` and the UI tests pass, CI is green on the pull request, and the documents match the code.

