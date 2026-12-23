# CLAUDE.md

Guidance for AI assistants and humans working in the Pump Telemetry Monitor repository.

## Project overview

Pump Telemetry Monitor watches telemetry from four pumps and raises an alert when a reading looks abnormal:

- pressure above a threshold
- a sequence number that arrives out of order
- a device that has been silent for more than 5 seconds
- vibration or bearing temperature past a warning or critical limit, or flow below a limit
- a value rising fast enough to pass its limit within 15 seconds

It has two layers, and they follow different rules:

- **The core** (`src/PumpTelemetry`) is a small console app and library: simulators, one channel, one consumer, the alert detector. It has no UI, database, network call, authentication, or configuration system, and none should be added to it. The goal is a small, correct design that is easy to read and explain.
- **The MQTT adapter** (`src/PumpTelemetry.Mqtt`) and **the device process** (`src/PumpTelemetry.Devices`) let the pumps run as a separate program that publishes readings to a broker. They are optional: with `INGEST` unset the pumps are simulated in process and no broker is needed.
- **The host** (`src/PumpTelemetry.Dashboard`) runs the same pipeline behind a web server and adds what a deployed service needs: a browser page, settings from environment variables, and a container image. Anything that talks to the outside world lives here, as an adapter plugged into the core through `IAlertSink`, `IPipelineObserver`, or the list of producers. The core never references the host.

- `Architecture.md` shows the components, the runtime flow, and the shutdown order.
- `docs/performance.md` has measured throughput and latency, and how to reproduce them.
- `Tasks.md` is the build checklist, grouped by pull request.
- `docs/learning-ui.md` describes the page and its two views. `.railway/railway.ts` configures the public demo on Railway; preview a change to it with `railway config plan` before `railway config apply`, because a variable missing from the file is deleted from the service.
- `PRD.md` and `DECISIONS.md` are local planning notes. They are gitignored and may not exist in a clone.

## Tech stack

- .NET 10, C#, nullable reference types on, warnings as errors
- The core is a console app with a plain `Main`: no Generic Host, no dependency injection container. The host is ASP.NET Core and uses both
- `System.Threading.Channels`, `Task`, `CancellationTokenSource`, `PeriodicTimer`, `TimeProvider` (all built in)
- xUnit with its built-in `Assert`
- In the host only: Npgsql for Postgres, and OpenTelemetry to send metrics over OTLP
- In the MQTT adapter only: MQTTnet
- In the page (`ui/`) only: React, and Three.js for the 3D pump hall. `ui/src/plant/visuals.ts` decides what a reading means for the picture and is pure and tested; the scene only draws the result. The trend charts in `ui/src/operations` are hand drawn SVG with no chart library, and their arithmetic (`history.ts`, `chart.ts`, `headroom.ts`) is pure and tested the same way. `ui/src/status.ts` decides what the bar at the top and the pump cards say (running or not, the alert counts, each pump's state) and is pure and tested too
- In the page's browser tests (`ui/e2e`) only: Playwright. They run against a running host, so they are not part of `npm test` or CI
- In the integration tests only: Testcontainers, which starts a real Postgres in Docker
- `Microsoft.Extensions.TimeProvider.Testing` (`FakeTimeProvider`) in the test project only

## Commands

| Task | Command |
|------|---------|
| Build | `dotnet build` |
| Run the app | `dotnet run --project src/PumpTelemetry` |
| Run all tests (the integration tests need Docker running) | `dotnet test` |
| Run only the tests that need no Docker | `dotnet test tests/PumpTelemetry.Tests` |
| Run one test class | `dotnet test --filter "FullyQualifiedName~AlertDetectorTests"` |
| Format | `dotnet format` |
| Run the dashboard host | `dotnet run --project src/PumpTelemetry.Dashboard` |
| Run everything in containers | `docker compose up --build` |
| Run the load test | `dotnet run -c Release --project src/PumpTelemetry.LoadTest` |
| Run the page's browser tests (needs a running host; `BASE_URL` picks which) | `cd ui && npm run e2e` |
| Run the pumps as their own process (needs a broker on localhost:1883) | `dotnet run --project src/PumpTelemetry.Devices` |

## Architecture rules

These rules are about the core. The host is called from several threads (web requests, the consumer, producers), so it may use locks and concurrent collections where it says why.

Data flows one way: device simulators and the silence watchdog write to one channel, a single consumer reads it, the consumer calls the alert detector, and alerts go to a sink.

- **One consumer owns all alert state.** `AlertDetector` is a plain synchronous class with per-device state in a `Dictionary`. It has no locks and no reference to tasks, channels, or the console.
- **No extra concurrency machinery.** Do not add `lock`, `ConcurrentDictionary`, `Task.Run` wrappers, or new threads. The single consumer makes them unnecessary.
- **Alerts are written one at a time.** An alert that cannot be written is reported and the message is counted as failed once, after the other alerts from that message have been written.
- **One exception: the dropped readings counter.** The channel's drop callback runs on producer threads, so that counter uses `Interlocked`. It counts dropped readings only, not dropped ticks.
- **Producers never wait.** The channel is bounded with `DropOldest`. Capacity is a constructor parameter (default 1,000) so tests can choose it.
- **Silence checks go through the channel.** The watchdog writes a tick message once per second. It never touches detector state directly.
- **Messages are stamped when they are written.** A reading message and a tick each carry `TimeProvider.GetTimestamp()` from the moment the producer wrote them. The detector measures silence between those two stamps and never from the time the consumer handled a message, so a backed up channel cannot distort it.
- **Shutdown order is fixed.** Cancel the token, await every producer and the watchdog, complete the writer, then await the consumer. A producer or a consumer that fails cancels the token too, so a failure stops the app instead of going unnoticed. The consumer reads until the channel completes and takes no cancellation token on the read, so buffered readings are never lost.
- **Time comes from `TimeProvider`.** Use `DateTimeOffset` in UTC from `TimeProvider.GetUtcNow()` for a time of day, such as the timestamp on a reading or an alert. Measure elapsed time with `TimeProvider.GetTimestamp()` and `GetElapsedTime()`, because the time of day can jump when the system clock is corrected. Never use `DateTime.Now`.
- **Randomness is per device.** Each simulator owns one seeded `Random`. `Random` is not thread safe, and seeds keep runs repeatable. Every reading draws the same number of random values, so a fault never shifts the noise on later readings.
- **The pump model is pure.** `PumpModel` has no noise, no clock, and no state: the simulator passes it how long a machine fault has been running and adds the sensor noise itself. A machine fault is timed with `TimeProvider.GetTimestamp()` from the reading it started on.
- **Alert text uses the invariant culture.** Format numbers in alert details with `string.Create(CultureInfo.InvariantCulture, ...)`, so output and exact-match tests do not depend on the machine's regional settings.
- **Settings live in code.** Thresholds and timeouts are defaults on `AlertOptions`. Do not add config files or command line parsing to the core. The host reads its own settings (such as `PORT`) from environment variables, in one place: `HostSettings`.
- **Interfaces need a reason.** `IAlertSink` exists so tests can collect alerts. Do not add an interface that has only one implementation and no test that needs it.

## Host rules

- **The pipeline never waits for the outside world.** An adapter that does I/O takes its work through its own bounded queue and does the I/O on its own loop, the way `StorageWriter` does. A slow or unreachable database may cost stored rows, which are counted, but never slows the consumer or holds back an alert.
- **Writes are safe to repeat.** A stored reading is keyed on device, time, and sequence number, and inserts skip rows that exist, so a batch can be retried.
- **The host runs without its extras.** With no `DATABASE_URL` nothing is stored and everything else works.
- **Readings from outside are one more producer.** `MqttReadingSource` writes each reading it receives to the channel with `TryWrite` and stamps it on arrival, so every architecture rule about producers still holds. A payload is validated before it is trusted, and a bad one is counted and skipped.
- **Delivery is at least once.** A duplicate reading is reported as out of order by the detector and stored once.
- **Metrics are recorded with the built in meters.** `PipelineMetrics` uses `System.Diagnostics.Metrics` and knows nothing about where the numbers go. OpenTelemetry is set up in one place, `DashboardHost`, and only when `OTEL_EXPORTER_OTLP_METRICS_ENDPOINT` is set.
- **A public page protects itself.** With `DEMO_MODE=true`, `DemoGuard` resumes a paused consumer after 30 seconds, restarts a stopped run after 15, and resets a slowed consumer after 60, and the control endpoints are rate limited per address. The controls themselves stay open, because they are the point of the page.
- **Measuring the alerting is the host's business too.** `AlertInsights` watches what the detector reports and works out whether a trend warning came true (its limit alert followed within 30 seconds), how much notice it gave, how long an alert waited to be acknowledged, and how long a condition lasted. It times everything between the stamps on the messages, like the silence check. `PlantMetrics` reports each pump's last reading and its headroom. Neither changes anything in the core.
- **History is thinned by the database.** `GET /api/history` answers with about 240 points a pump whatever the time span, and each point keeps the worst value of its stretch of time (highest pressure, temperature, and vibration, lowest flow), never the average, so a short spike survives. With no database it answers with nothing and the page draws what the live stream gives it.
- **Acknowledging is the host's business.** `AlertAcknowledgements` remembers which active alerts an operator has acknowledged and forgets one when its condition clears. The detector knows nothing of it.
- **Stored data has a lifetime.** `RetentionJob` deletes rows older than `RETENTION_HOURS` (default 24).

## Alert behavior

- **Pressure:** every reading above the threshold alerts. A reading exactly at the threshold does not. There is no cooldown.
- **Out of order:** a reading alerts when its sequence number is at or below the highest one seen for that device. A duplicate therefore alerts. The highest value seen does not move backwards.
- **Gaps:** a jump forward (5, then 8) does not alert and is not tracked.
- **Severity:** every alert is `Warning` or `Critical`. `PressureHigh` and `DeviceSilent` are critical, `OutOfOrder` is a warning.
- **Limit alerts are states:** `VibrationHigh` (warning above 2.8 mm/s, critical above 7.1), `TemperatureHigh` (warning above 80 °C, critical above 95), and `FlowLow` (critical below 150 gpm) alert once when a level is entered and not again while the value stays there. A value exactly at a limit does not alert. The state clears when the value comes back through its limit by `ClearMargin` (10%). A critical state that eases becomes a warning without a new alert.
- **Trend warning:** pressure, vibration, and bearing temperature each have a smoothed value and rate (exponential averages with a 2 second time constant, timed from the receive stamps). One `TrendWarning` is raised when a rising value is on course to pass its limit within 15 seconds, and it is armed again when the rate is no longer positive. A reading at or past the limit is not fed to the trend. While flow is low the trends are reset, so a restart is not mistaken for a climb.
- **Out of order readings change no state:** they raise `OutOfOrder` (and `PressureHigh` if above the threshold) but do not move a limit state or a trend.
- **Active alerts:** `AlertDetector.ActiveAlerts()` lists the conditions that hold now. It is a copy for the consumer to pass on, like `Snapshot`.
- **Silence:** a device alerts once when it has been quiet for more than 5 seconds, measured as elapsed time from when the app received its last reading to when the tick was written. Time a message spends waiting in the channel does not count. The alert resets when the device sends again. A device that has never sent a reading is not tracked.

## Testing

Every change ships with tests. A change without tests is not done.

- No real waiting. Never use `Task.Delay` or `Thread.Sleep` to wait for a result. A test that needs a running loop waits for its first message or alert, with a timeout.
- Use `FakeTimeProvider` to drive time in detector tests only. The one exception is the test clock in `AlertDetectorTests` that steps the time of day without any time passing, which `FakeTimeProvider` cannot do. Never use a fake clock to drive timers or delays in the real async pipeline. A pipeline test may use one purely as a source of timestamps. The `DemoGuard` and `PipelineMetrics` tests do the same, and so do the simulator's machine fault tests: the fake clock supplies timestamps, and the test calls the code under test directly.
- Test the simulator's behavior through `NextReading()`, `NextMessage()`, and `NextDelay()`, which never wait. Its loop has one test: it stops cleanly on cancellation. The watchdog has the same single test.
- Pipeline tests complete the writer and await the consumer task with a timeout.
- Each test has one exact expected result. Range checks are only for values that are random by design, such as a simulated pressure with its sensor noise, or read from the real clock, such as the timestamp on a tick in the watchdog's loop test.
- SQL is tested against a real Postgres in `tests/PumpTelemetry.IntegrationTests`, never against a fake. Those tests wait for tasks to finish, with a timeout, and never sleep. Logic that needs no database, such as batching and retries, is tested in `tests/PumpTelemetry.Tests` with a delegate standing in for the database.
- Bug fixes start with a failing test that reproduces the bug.
- Do not delete, skip, or weaken a test to make a change pass without explicit approval.
- Run `dotnet build` and `dotnet test` before calling a task complete, and report the actual results.

## Code conventions

- Records for immutable messages (`TelemetryReading`, `TelemetryMessage`, `Alert`).
- Names match the domain: device, reading, alert, threshold, tick.
- Small, focused classes. No dead code, commented out code, or unexplained TODOs.
- Add no NuGet packages to the core project. A package in the host or in a test project needs a stated reason.
- Never commit secrets.

## Workflow

1. Read this file, `Architecture.md`, and the relevant section of `Tasks.md` before starting.
2. Work on a feature branch, one pull request per task group in `Tasks.md`. Never commit directly to the default branch. Merge only when every CI check on the pull request has passed.
3. Write the tests first or alongside the code.
4. Run the build and the tests, and fix any failure.
5. Update `README.md`, `Architecture.md`, `Tasks.md`, and this file in the same change when behavior, structure, or commands change.
6. Use clear commit messages that say what changed and why.

## Definition of done

- [ ] `dotnet build` has zero warnings
- [ ] `dotnet test` passes with no real delays, and the UI's `npm test`, `npm run build`, and `npm run lint` pass when `ui/` changed
- [ ] CI is green on the pull request
- [ ] Tests added or updated for the change
- [ ] The architecture rules above still hold
- [ ] Relevant `.md` files updated
