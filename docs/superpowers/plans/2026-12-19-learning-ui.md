# Learning UI Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A React page that shows the real Pump Telemetry Monitor pipeline running live, with controls to trigger each alert, slow the consumer, and watch the shutdown order.

**Architecture:** The core app gains optional hooks (a pipeline observer, a detector snapshot, simulator fault requests, a `RunAsync` overload). A new ASP.NET Core project runs the same `Program.RunAsync`, turns observer callbacks into JSON events, and streams them over Server-Sent Events. A Vite React app folds those events into screen state with a pure reducer.

**Tech Stack:** .NET 10, ASP.NET Core minimal API (shared framework only), xUnit, `FakeTimeProvider`; Vite, React, TypeScript, plain CSS, Vitest.

**Spec:** `docs/superpowers/specs/2026-12-19-learning-ui-design.md`

## Global Constraints

- All work is on the local branch `learning-ui`. Never push it, never merge it, never touch `main`.
- Nothing committed may describe the project as anything other than a standalone sample project.
- Commit messages and branch names carry no task or pull request numbers.
- `dotnet run --project src/PumpTelemetry` behaves exactly as before. Every core hook is optional and off by default.
- Existing tests are not deleted, skipped, or weakened. All 49 keep passing.
- No NuGet packages in `src/PumpTelemetry` or `src/PumpTelemetry.Dashboard`. Vitest is the only new test dependency.
- Nullable on and warnings as errors in every C# project. `dotnet build` has zero warnings.
- No `lock`, `ConcurrentDictionary`, or `Task.Run` in `src/PumpTelemetry`. The dashboard project may use them.
- Tests never wait in real time (`Task.Delay`, `Thread.Sleep`). Awaiting a task with a 10 second timeout is the existing pattern.
- Each test has one exact expected result. Range checks only for values that are random by design.
- Time comes from `TimeProvider`. Numbers in text use the invariant culture.
- The dashboard listens on `http://localhost:5080` only. The Vite dev server is on `http://localhost:5173`.
- Run `dotnet build` and `dotnet test` from the repository root before each commit.

## Review Focus

1. **A browser tab that stops reading the stream.** The pipeline must keep running at full speed. Pinned in Task 5 (`A_client_that_never_reads_does_not_block_publishing`).
2. **Stop pressed while the consumer delay is 2000 ms and the channel is full.** Shutdown must not take 50 times 2 seconds. Stopping resets the delay to zero first. Pinned in Task 6 (`Stopping_resets_the_consumer_delay_to_zero`).
3. **A run that fails by itself.** The UI must be told and the session must become startable again. Pinned in Task 6 (`A_run_that_fails_reports_the_failure_and_can_be_started_again`).
4. **The stream reconnects after the host restarts.** Stale pumps, alerts, and shutdown steps must be cleared. Pinned in Task 8 (`loading server state clears everything from the previous run`).
5. **A fault button clicked twice before the pump's next reading, or while stopped.** One fault is applied, and a stopped session answers 409 instead of failing. Pinned in Task 3 (`A_repeated_request_is_applied_once`) and Task 6 (`A_fault_is_rejected_when_not_running`).

---

## File map

| File | Status | Responsibility |
|---|---|---|
| `src/PumpTelemetry/Alerts/DeviceSnapshot.cs` | new | Record of one device's detector state |
| `src/PumpTelemetry/Alerts/AlertDetector.cs` | modify | Add `Snapshot` |
| `src/PumpTelemetry/Pipeline/IPipelineObserver.cs` | new | Observer interface |
| `src/PumpTelemetry/Pipeline/MessageHandled.cs` | new | Record passed to the observer |
| `src/PumpTelemetry/Pipeline/ShutdownStep.cs` | new | Enum of shutdown steps |
| `src/PumpTelemetry/Pipeline/TelemetryPipeline.cs` | modify | Call the observer |
| `src/PumpTelemetry/Simulation/DeviceFault.cs` | new | Enum of requestable faults |
| `src/PumpTelemetry/Simulation/DeviceSimulator.cs` | modify | `DeviceId`, `RequestFault` |
| `src/PumpTelemetry/Program.cs` | modify | `DefaultDevices`, `RunAsync` overload, shutdown steps |
| `src/PumpTelemetry.Dashboard/PumpTelemetry.Dashboard.csproj` | new | Web project |
| `src/PumpTelemetry.Dashboard/DashboardEvents.cs` | new | Event records and JSON options |
| `src/PumpTelemetry.Dashboard/EventBroadcaster.cs` | new | Observer that fans events out to clients |
| `src/PumpTelemetry.Dashboard/MonitorSession.cs` | new | Owns one run and its controls |
| `src/PumpTelemetry.Dashboard/DashboardHost.cs` | new | `Main` and the endpoints |
| `tests/PumpTelemetry.Tests/CollectingObserver.cs` | new | Test observer |
| `tests/PumpTelemetry.Tests/EventBroadcasterTests.cs`, `MonitorSessionTests.cs` | new | Dashboard tests |
| `ui/` | new | Vite React app (modules listed in Tasks 8 and 9) |
| `docs/learning-ui.md` | new | How to run and use the UI |

---

### Task 1: Detector snapshot

**Files:**
- Create: `src/PumpTelemetry/Alerts/DeviceSnapshot.cs`
- Modify: `src/PumpTelemetry/Alerts/AlertDetector.cs`
- Test: `tests/PumpTelemetry.Tests/AlertDetectorTests.cs` (add tests, reuse the file's existing helpers and `FakeTimeProvider` setup)

**Interfaces:**
- Produces: `public sealed record DeviceSnapshot(string DeviceId, long HighestSequence, TimeSpan QuietFor, bool SilenceAlerted);`
- Produces: `public IReadOnlyList<DeviceSnapshot> AlertDetector.Snapshot(long asOfTimestamp)`, one entry per tracked device in the order devices were first seen. `QuietFor` is `timeProvider.GetElapsedTime(device.LastSeenTimestamp, asOfTimestamp)`.

- [ ] **Step 1: Write the failing tests**

  - `Snapshot_is_empty_before_any_reading`: a new detector returns an empty list.
  - `Snapshot_reports_each_devices_highest_sequence_and_quiet_time`: process `pump-1` sequence 5 at stamp T0, advance the fake clock 2 s, process `pump-2` sequence 9, advance 1 s, take stamp T. `Snapshot(T)` equals `[("pump-1", 5, 3 s, false), ("pump-2", 9, 1 s, false)]`.
  - `Snapshot_keeps_the_highest_sequence_after_a_late_reading`: process sequences 5 then 3 for one device. `HighestSequence` is 5.
  - `Snapshot_shows_the_silence_flag_after_the_alert_and_clears_it_on_the_next_reading`: process a reading, advance 6 s, `CheckSilence`, snapshot has `SilenceAlerted == true` and `QuietFor == 6 s`. Process another reading, snapshot at that stamp has `SilenceAlerted == false` and `QuietFor == TimeSpan.Zero`.

- [ ] **Step 2: Run them and confirm they fail to compile**

  Run: `dotnet test --filter "FullyQualifiedName~AlertDetectorTests"`
  Expected: build error, `Snapshot` and `DeviceSnapshot` not defined.

- [ ] **Step 3: Add the record and `Snapshot`.** `Snapshot` does not change any state.

- [ ] **Step 4: Run the tests**

  Run: `dotnet test`
  Expected: all pass, 53 total.

- [ ] **Step 5: Commit**

  ```bash
  git add src/PumpTelemetry/Alerts tests/PumpTelemetry.Tests/AlertDetectorTests.cs
  git commit -m "Add a read-only snapshot of the detector's device state"
  ```

---

### Task 2: Pipeline observer

**Files:**
- Create: `src/PumpTelemetry/Pipeline/IPipelineObserver.cs`, `MessageHandled.cs`, `ShutdownStep.cs`
- Modify: `src/PumpTelemetry/Pipeline/TelemetryPipeline.cs`
- Create: `tests/PumpTelemetry.Tests/CollectingObserver.cs`
- Test: `tests/PumpTelemetry.Tests/TelemetryPipelineTests.cs`

**Interfaces:**
- Consumes: `AlertDetector.Snapshot(long)` from Task 1.
- Produces:

  ```csharp
  public interface IPipelineObserver
  {
      ValueTask OnMessageHandledAsync(MessageHandled handled);
      void OnReadingDropped(TelemetryReading reading);
      void OnShutdownStep(ShutdownStep step);
  }

  public sealed record MessageHandled(
      TelemetryMessage Message,
      IReadOnlyList<Alert> Alerts,
      IReadOnlyList<DeviceSnapshot> Devices,
      int ChannelDepth,
      PipelineStats Stats);

  public enum ShutdownStep { CancelRequested, ProducersStopped, WriterCompleted, ConsumerDrained }
  ```

- Produces: `TelemetryPipeline(AlertDetector detector, IAlertSink sink, int capacity = DefaultCapacity, IPipelineObserver? observer = null)`.
- Produces (tests): `CollectingObserver : IPipelineObserver` with `List<MessageHandled> Handled`, `List<TelemetryReading> Dropped`, `List<ShutdownStep> Steps`, and a settable `Func<MessageHandled, ValueTask>? OnHandled` that the handled callback awaits after recording.

**Behavior to implement in `TelemetryPipeline`:**
- `Handle` returns the alerts it wrote. After it returns, still inside the per-message `try`, the consumer awaits `observer.OnMessageHandledAsync(...)`.
- `Devices` is `_detector.Snapshot(stamp)` where `stamp` is the reading's `ReceivedTimestamp` or the tick's `Timestamp`. `ChannelDepth` is `_channel.Reader.Count`. `Stats` is the pipeline's own `Stats` object.
- A message whose alert could not be written throws from `Handle` as today, so the observer is not called for that message.
- `OnDropped` calls `observer.OnReadingDropped` for readings only, after recording the drop.
- `OnShutdownStep` is not called by the pipeline. Task 4 calls it.

- [ ] **Step 1: Write the failing tests** (all complete the writer and await the consumer with the existing `Timeout`)

  - `Observer_sees_each_message_with_its_alerts_and_the_device_state`: write `pump-1` sequence 1 at pressure 150.0, then sequence 2 at 50.0. `Handled.Count == 2`; the first has exactly one `PressureHigh` alert and `Devices == [("pump-1", 1, TimeSpan.Zero, false)]`; the second has no alerts and `HighestSequence == 2`.
  - `Observer_sees_ticks`: write one reading then one `Tick`. `Handled[1].Message` is a `TelemetryMessage.Tick`.
  - `Observer_sees_the_channel_depth_left_behind`: write 3 readings before starting the consumer. `Handled.Select(h => h.ChannelDepth)` equals `[2, 1, 0]`.
  - `Consumer_waits_for_the_observer_before_reading_the_next_message`: `OnHandled` returns a `TaskCompletionSource` task and signals a second `TaskCompletionSource` when first called. Write 2 readings, start the consumer, await the signal, assert `Handled.Count == 1`, complete the first source, complete the writer, await the consumer, assert `Handled.Count == 2`.
  - `An_observer_that_throws_is_counted_as_a_failed_message_and_the_loop_carries_on`: `OnHandled` throws on the first call only. After 2 readings, `Stats.MessagesFailed == 1` and `Stats.ReadingsProcessed == 2`.
  - `Observer_is_told_about_each_dropped_reading`: capacity 10, write 25 readings before starting the consumer. `Dropped.Select(r => r.SequenceNumber)` equals 1 through 15.
  - `Dropped_ticks_are_not_reported`: capacity 1, write a `Tick` then a reading. `Dropped` is empty.

- [ ] **Step 2: Run them and confirm they fail to compile**

  Run: `dotnet test --filter "FullyQualifiedName~TelemetryPipelineTests"`
  Expected: build error, `IPipelineObserver` not defined.

- [ ] **Step 3: Add the three types, `CollectingObserver`, and the pipeline changes.**

- [ ] **Step 4: Run the tests**

  Run: `dotnet test`
  Expected: all pass, 60 total.

- [ ] **Step 5: Commit**

  ```bash
  git add src/PumpTelemetry/Pipeline tests/PumpTelemetry.Tests
  git commit -m "Let an optional observer watch what the consumer handles"
  ```

---

### Task 3: Simulator fault requests

**Files:**
- Create: `src/PumpTelemetry/Simulation/DeviceFault.cs`
- Modify: `src/PumpTelemetry/Simulation/DeviceSimulator.cs`
- Test: `tests/PumpTelemetry.Tests/DeviceSimulatorTests.cs`

**Interfaces:**
- Produces: `public enum DeviceFault { PressureSpike, SequenceSwap, Silence }`
- Produces: `public string DeviceSimulator.DeviceId { get; }` and `public void DeviceSimulator.RequestFault(DeviceFault fault)`.

**Behavior:**
- One pending flag per fault kind, each an `int` set with `Interlocked.Exchange(ref flag, 1)` and taken with `Interlocked.Exchange(ref flag, 0) == 1`. Add a comment saying requests come from another thread and that this is the second piece of shared state in the app.
- `NextReading()` takes the spike flag and, if set, reports `profile.PressureSpikeValue`. It still draws the normal pressure from `Random` first, as the scheduled spike does, so later readings are unchanged.
- `NextReading()` takes the swap flag and, if set, this reading gets sequence number `_readingCount + 1` and the next gets `_readingCount - 1`, the same pair the scheduled swap produces. Keep the pending second half in a plain `long` field. Only the simulator's own task touches it.
- `NextDelay()` takes the silence flag and, if set, returns `profile.SilenceDuration` without drawing from `Random`.
- Scheduled faults keep working and are not cancelled by a request.

- [ ] **Step 1: Write the failing tests** (profile: `DeviceId = "pump-1"`, `Seed = 1`, no scheduled faults)

  - `A_requested_spike_applies_to_the_next_reading_only`: build two simulators from the same profile. Request `PressureSpike` on the first. Its first reading has `Pressure == 130.0`. Its second reading's `Pressure` equals the second reading of the untouched simulator.
  - `A_requested_swap_exchanges_the_next_two_sequence_numbers`: request `SequenceSwap`, take three readings. Sequence numbers equal `[2, 1, 3]`.
  - `A_requested_silence_applies_to_the_next_delay_only`: request `Silence`, call `NextReading()`, then `NextDelay() == TimeSpan.FromSeconds(7)`. Call `NextReading()` again, then `NextDelay()` is between 100 and 500 ms inclusive (random by design).
  - `A_repeated_request_is_applied_once`: request `PressureSpike` twice, take two readings. Exactly the first is 130.0.
  - `DeviceId_comes_from_the_profile`: equals `"pump-1"`.

- [ ] **Step 2: Run them and confirm they fail to compile**

  Run: `dotnet test --filter "FullyQualifiedName~DeviceSimulatorTests"`
  Expected: build error, `RequestFault` not defined.

- [ ] **Step 3: Implement as described above.**

- [ ] **Step 4: Run the tests**

  Run: `dotnet test`
  Expected: all pass, 65 total.

- [ ] **Step 5: Commit**

  ```bash
  git add src/PumpTelemetry/Simulation tests/PumpTelemetry.Tests/DeviceSimulatorTests.cs
  git commit -m "Let a caller request a one-off fault from a simulated device"
  ```

---

### Task 4: `RunAsync` overload and shutdown steps

**Files:**
- Modify: `src/PumpTelemetry/Program.cs`
- Test: `tests/PumpTelemetry.Tests/ProgramTests.cs`

**Interfaces:**
- Consumes: `IPipelineObserver`, `ShutdownStep` (Task 2); `DeviceSimulator` (Task 3).
- Produces: `public static IReadOnlyList<DeviceProfile> Program.DefaultDevices { get; }`, holding the four profiles that are currently local to `Main`, with their comment. `Main` uses it.
- Produces:

  ```csharp
  public static Task<PipelineStats> RunAsync(
      IReadOnlyList<DeviceSimulator> simulators,
      IAlertSink sink,
      TimeProvider timeProvider,
      CancellationTokenSource shutdown,
      IPipelineObserver? observer = null,
      int capacity = TelemetryPipeline.DefaultCapacity)
  ```

- The existing `RunAsync(IReadOnlyList<DeviceProfile>, ...)` keeps its signature, builds the simulators, and calls the new overload.

**Behavior:** the shutdown order does not change. The observer is told after each step:
- `CancelRequested` straight after `shutdown.Cancel()`.
- `ProducersStopped` when `Task.WhenAll(producers)` has finished, whether it succeeded or threw.
- `WriterCompleted` straight after `pipeline.Writer.Complete()`.
- `ConsumerDrained` after `await consumer` succeeds. Not reported if the consumer failed.

- [ ] **Step 1: Write the failing tests**

  - `Shutdown_steps_are_reported_in_order`: one simulator with `PressureSpikeEvery = 1`, the existing `SignallingSink`, a `CollectingObserver`. Await the first alert, cancel, await the run. `observer.Steps` equals `[CancelRequested, ProducersStopped, WriterCompleted, ConsumerDrained]`.
  - `The_observer_and_capacity_reach_the_pipeline`: same setup. After the run, `observer.Handled.Count` equals `stats.ReadingsProcessed` plus the number of handled ticks (`observer.Handled.Count(h => h.Message is TelemetryMessage.Tick)`).
  - `Default_devices_are_the_four_pumps`: `Program.DefaultDevices.Select(d => d.DeviceId)` equals `["pump-1", "pump-2", "pump-3", "pump-4"]`.

- [ ] **Step 2: Run them and confirm they fail to compile**

  Run: `dotnet test --filter "FullyQualifiedName~ProgramTests"`
  Expected: build error, no matching `RunAsync` overload.

- [ ] **Step 3: Implement the overload, the step reports, and `DefaultDevices`.**

- [ ] **Step 4: Run the tests, then the console app**

  Run: `dotnet test`
  Expected: all pass, 68 total.

  Run: `dotnet run --project src/PumpTelemetry`, wait 15 seconds, press Ctrl+C.
  Expected: the same banner, alert lines, and `Stopped.` summary as before.

- [ ] **Step 5: Commit**

  ```bash
  git add src/PumpTelemetry/Program.cs tests/PumpTelemetry.Tests/ProgramTests.cs
  git commit -m "Report each shutdown step and accept ready-made simulators"
  ```

---

### Task 5: Dashboard project and event broadcaster

**Files:**
- Create: `src/PumpTelemetry.Dashboard/PumpTelemetry.Dashboard.csproj` (`Microsoft.NET.Sdk.Web`, `net10.0`, implicit usings, nullable, warnings as errors, project reference to `../PumpTelemetry/PumpTelemetry.csproj`)
- Create: `src/PumpTelemetry.Dashboard/DashboardEvents.cs`, `EventBroadcaster.cs`
- Create: `src/PumpTelemetry.Dashboard/DashboardHost.cs` with an empty `public static void Main(string[] args)` for now, so the project builds
- Modify: `PumpTelemetry.slnx` (add the project under `/src/`), `tests/PumpTelemetry.Tests/PumpTelemetry.Tests.csproj` (add a project reference)
- Test: `tests/PumpTelemetry.Tests/EventBroadcasterTests.cs`

**Interfaces:**
- Consumes: `IPipelineObserver`, `MessageHandled`, `ShutdownStep`, `DeviceSnapshot`.
- Produces, in namespace `PumpTelemetry.Dashboard`:

  ```csharp
  public sealed class EventBroadcaster(TimeProvider timeProvider) : IPipelineObserver
  {
      public const int ClientCapacity = 500;
      public int ConsumerDelayMilliseconds { get; set; }   // backed by Volatile.Read / Volatile.Write
      public Subscription Subscribe();
      public void Publish(DashboardEvent dashboardEvent);
  }

  public sealed class Subscription : IDisposable   // Dispose removes the client
  {
      public ChannelReader<string> Reader { get; }
  }
  ```

- Produces the event records, all deriving from `public abstract record DashboardEvent(string Type)` and serialized with `DashboardJson.Options` (`JsonSerializerDefaults.Web`, so camelCase; enums as camelCase strings):

  | Record | `type` | Properties |
  |---|---|---|
  | `RunStarted` | `run-started` | `IReadOnlyList<string> Devices`, `double PressureThreshold`, `double SilenceTimeoutSeconds`, `int Capacity`, `int ConsumerDelayMs` |
  | `MessageHandledEvent` | `message-handled` | `string Kind` (`reading` or `tick`), `ReadingDto? Reading`, `double WaitedMs`, `IReadOnlyList<AlertDto> Alerts`, `IReadOnlyList<DeviceDto> Devices`, `int ChannelDepth`, `StatsDto Stats` |
  | `ReadingDropped` | `reading-dropped` | `string DeviceId`, `long SequenceNumber`, `long DroppedTotal` |
  | `FaultRequested` | `fault-requested` | `string DeviceId`, `DeviceFault Fault` |
  | `ConsumerDelayChanged` | `consumer-delay-changed` | `int Milliseconds` |
  | `ShutdownStepEvent` | `shutdown-step` | `ShutdownStep Step` |
  | `RunStopped` | `run-stopped` | `StatsDto? Stats`, `string? Failure` |

  DTOs: `ReadingDto(string DeviceId, DateTimeOffset Timestamp, double Pressure, double Temperature, long SequenceNumber)`, `AlertDto(AlertType Type, string DeviceId, DateTimeOffset Timestamp, string Detail)`, `DeviceDto(string DeviceId, long HighestSequence, double QuietSeconds, bool SilenceAlerted)`, `StatsDto(long ReadingsProcessed, long AlertsRaised, long ReadingsDropped, long MessagesFailed)`.

**Behavior:**
- `Publish` serializes once (as the event's runtime type, so derived properties are written) and `TryWrite`s the string to every client's channel. Each client channel is bounded at `ClientCapacity` with `DropOldest`. Clients live in a `ConcurrentDictionary<Guid, Channel<string>>`.
- `OnMessageHandledAsync` publishes a `MessageHandledEvent`. `WaitedMs` is `timeProvider.GetElapsedTime(stamp).TotalMilliseconds`, where `stamp` is the message's own timestamp. Then, if `ConsumerDelayMilliseconds > 0`, it awaits `Task.Delay(delay, timeProvider)`.
- `OnReadingDropped` publishes `ReadingDropped`, with `DroppedTotal` from its own `Interlocked` counter. `Publish(RunStarted)` resets that counter to zero.
- `OnShutdownStep` publishes `ShutdownStepEvent`.
- The broadcaster does not implement `IAlertSink`. Alerts reach the browser inside `message-handled`. The session passes a `ConsoleAlertSink`, so the terminal still prints each alert. Update the "Components" paragraph of the spec to say this.

- [ ] **Step 1: Write the failing tests** (`FakeTimeProvider` as the clock, here only as a source of timestamps and to release the delay)

  - `A_handled_reading_becomes_a_message_handled_event`: subscribe, take a stamp, advance 250 ms, call `OnMessageHandledAsync` with a reading (`pump-1`, pressure 130.0, temperature 40.0, sequence 7), one `PressureHigh` alert, one snapshot `("pump-1", 7, 0 s, false)`, depth 3, and a `PipelineStats`. Parse the one string read from the subscription with `JsonDocument` and assert: `type == "message-handled"`, `kind == "reading"`, `reading.sequenceNumber == 7`, `waitedMs == 250`, `alerts[0].type == "pressureHigh"`, `devices[0].highestSequence == 7`, `channelDepth == 3`.
  - `A_handled_tick_has_no_reading`: `kind == "tick"` and `reading` is JSON null.
  - `A_dropped_reading_is_counted_from_one`: two `OnReadingDropped` calls give `droppedTotal` 1 then 2.
  - `Run_started_resets_the_dropped_count`: drop one, publish `RunStarted`, drop one. The last event has `droppedTotal == 1`.
  - `A_shutdown_step_is_published_by_name`: `OnShutdownStep(ShutdownStep.WriterCompleted)` gives `step == "writerCompleted"`.
  - `Every_subscriber_receives_each_event`: two subscriptions each read the same string.
  - `A_disposed_subscription_receives_nothing_more`: after `Dispose`, a publish leaves `Reader.TryRead` false.
  - `A_client_that_never_reads_does_not_block_publishing`: subscribe, publish `ClientCapacity + 10` `ConsumerDelayChanged` events with `Milliseconds` equal to the index. The loop returns, `Reader.Count == ClientCapacity`, and the first string read has `milliseconds == 10`.
  - `The_consumer_delay_holds_the_handled_callback`: set `ConsumerDelayMilliseconds = 200`, call `OnMessageHandledAsync`, assert the returned task is not completed, advance the fake clock 200 ms, await it with the timeout.
  - `No_delay_completes_straight_away`: with the delay at 0 the returned `ValueTask` has `IsCompletedSuccessfully == true`.

- [ ] **Step 2: Run them and confirm they fail to compile**

  Run: `dotnet test --filter "FullyQualifiedName~EventBroadcasterTests"`
  Expected: build error, `EventBroadcaster` not defined.

- [ ] **Step 3: Create the project, the events, and the broadcaster.**

- [ ] **Step 4: Run the tests**

  Run: `dotnet build` then `dotnet test`
  Expected: zero warnings, all pass, 78 total.

- [ ] **Step 5: Commit**

  ```bash
  git add src/PumpTelemetry.Dashboard PumpTelemetry.slnx tests/PumpTelemetry.Tests docs/superpowers/specs
  git commit -m "Add a dashboard project that turns pipeline activity into events"
  ```

---

### Task 6: Monitor session

**Files:**
- Create: `src/PumpTelemetry.Dashboard/MonitorSession.cs`
- Test: `tests/PumpTelemetry.Tests/MonitorSessionTests.cs`

**Interfaces:**
- Consumes: `EventBroadcaster`, the event records (Task 5); `Program.RunAsync` simulator overload and `Program.DefaultDevices` (Task 4); `DeviceSimulator.RequestFault` (Task 3).
- Produces:

  ```csharp
  public sealed class MonitorSession(
      EventBroadcaster broadcaster,
      TimeProvider timeProvider,
      IReadOnlyList<DeviceProfile>? devices = null)   // null means Program.DefaultDevices
  {
      public const int ChannelCapacity = 50;
      public const int MaxConsumerDelayMilliseconds = 2000;

      public bool Start();                 // false when already running
      public Task<bool> StopAsync();       // false when not running; completes when the run has ended
      public FaultResult RequestFault(string deviceId, DeviceFault fault);
      public bool SetConsumerDelay(int milliseconds);   // false outside 0..2000
      public SessionState GetState();
  }

  public enum FaultResult { Accepted, UnknownDevice, NotRunning }

  public sealed record SessionState(
      bool Running, IReadOnlyList<string> Devices, double PressureThreshold,
      double SilenceTimeoutSeconds, int Capacity, int ConsumerDelayMs);
  ```

**Behavior:**
- `Start` builds fresh simulators and a fresh `CancellationTokenSource`, publishes `RunStarted`, and starts `PumpTelemetry.Program.RunAsync(simulators, new ConsoleAlertSink(), timeProvider, shutdown, broadcaster, ChannelCapacity)`.
- When that task ends, for any reason, the session publishes `RunStopped` (stats on success, `Failure = exception.Message` on failure) and becomes not running. A failed run never throws out of the session.
- `StopAsync` first sets the consumer delay to 0 and publishes `ConsumerDelayChanged(0)` if it was not already 0, then cancels and awaits the run.
- `RequestFault` checks running first, then the device id. When accepted it calls the simulator and publishes `FaultRequested`.
- `SetConsumerDelay` sets `broadcaster.ConsumerDelayMilliseconds` and publishes `ConsumerDelayChanged`. It works whether or not a run is active.
- Threshold and timeout in `SessionState` and `RunStarted` come from `new AlertOptions()`.
- `Start`, `StopAsync`, and `RequestFault` are called from request threads, so guard the running state with a `System.Threading.Lock`.

- [ ] **Step 1: Write the failing tests** (`TimeProvider.System`; each test subscribes before starting and reads events with the 10 second timeout; a helper reads until an event of a given `type` arrives)

  - `Starting_publishes_run_started_with_the_settings`: the first event is `run-started` with `devices == ["pump-1","pump-2","pump-3","pump-4"]`, `pressureThreshold == 100`, `silenceTimeoutSeconds == 5`, `capacity == 50`. Stop at the end.
  - `Starting_twice_is_rejected`: second `Start()` is false.
  - `Stopping_when_not_running_is_rejected`: `await StopAsync()` is false.
  - `Stopping_publishes_the_four_steps_then_run_stopped`: start, wait for the first `message-handled`, stop. The `shutdown-step` events in order are `cancelRequested`, `producersStopped`, `writerCompleted`, `consumerDrained`, followed by `run-stopped` with `failure` null. `GetState().Running` is false.
  - `A_session_can_be_started_again_after_stopping`: start, stop, `Start()` is true. Stop.
  - `A_fault_for_an_unknown_device_is_rejected`: while running, `RequestFault("pump-9", DeviceFault.PressureSpike) == FaultResult.UnknownDevice`.
  - `A_fault_is_rejected_when_not_running`: `FaultResult.NotRunning`.
  - `An_accepted_spike_shows_up_as_a_pressure_alert`: devices `[new() { DeviceId = "pump-1", Seed = 1 }]`. Start, request `PressureSpike`, read until a `message-handled` whose `alerts` is not empty. Its `alerts[0].type == "pressureHigh"` and `reading.pressure == 130`.
  - `A_delay_outside_the_range_is_rejected`: `SetConsumerDelay(-1)` and `SetConsumerDelay(2001)` are false, `SetConsumerDelay(2000)` is true and `GetState().ConsumerDelayMs == 2000`.
  - `Stopping_resets_the_consumer_delay_to_zero`: start, `SetConsumerDelay(2000)`, stop. `GetState().ConsumerDelayMs == 0` and a `consumer-delay-changed` event with `milliseconds == 0` was published before `run-stopped`.
  - `A_run_that_fails_reports_the_failure_and_can_be_started_again`: devices `[new() { DeviceId = "pump-1", Seed = 1, SilenceEvery = 1, SilenceDuration = TimeSpan.FromSeconds(-5) }]`. Start, read until `run-stopped`. Its `failure` is a non-empty string. Then `GetState().Running` is false and `Start()` is true (read until the next `run-stopped` to let it finish).

- [ ] **Step 2: Run them and confirm they fail to compile**

  Run: `dotnet test --filter "FullyQualifiedName~MonitorSessionTests"`
  Expected: build error, `MonitorSession` not defined.

- [ ] **Step 3: Implement `MonitorSession`.**

- [ ] **Step 4: Run the tests**

  Run: `dotnet test`
  Expected: all pass, 89 total.

- [ ] **Step 5: Commit**

  ```bash
  git add src/PumpTelemetry.Dashboard/MonitorSession.cs tests/PumpTelemetry.Tests/MonitorSessionTests.cs
  git commit -m "Add a session that owns one run and its controls"
  ```

---

### Task 7: HTTP endpoints

**Files:**
- Modify: `src/PumpTelemetry.Dashboard/DashboardHost.cs`

**Interfaces:**
- Consumes: `MonitorSession`, `EventBroadcaster`, `DashboardJson.Options`.
- Produces the HTTP API the UI calls:

  | Method and path | Success | Errors |
  |---|---|---|
  | `GET /api/events` | `text/event-stream`; each event is `data: <json>\n\n`, flushed after each | |
  | `GET /api/state` | 200 with `SessionState` as camelCase JSON | |
  | `POST /api/devices/{id}/faults/{kind}` | 202; `kind` is `spike`, `swap`, or `silence` | 404 unknown kind or device, 409 not running |
  | `POST /api/consumer/delay` | 204; body `{ "milliseconds": n }` | 400 out of range or unreadable body |
  | `POST /api/run/stop` | 204 once the run has ended | 409 not running |
  | `POST /api/run/start` | 204 | 409 already running |

**Behavior:**
- `Main` builds a `WebApplication`, calls `UseUrls("http://localhost:5080")`, registers `TimeProvider.System`, `EventBroadcaster`, and `MonitorSession` as singletons, maps the endpoints, starts the session, runs the app, and stops the session when the host shuts down (`ApplicationStopping`).
- The events endpoint subscribes, writes until the request is aborted, and disposes the subscription in a `finally`. It sets `Cache-Control: no-cache`.
- Error responses carry a one-line plain text reason, which the UI shows.
- No tests at this level (see the spec). The checks below are manual.

- [ ] **Step 1: Implement the host and endpoints.**

- [ ] **Step 2: Build**

  Run: `dotnet build`
  Expected: zero warnings, zero errors.

- [ ] **Step 3: Check it by hand**

  Run in one terminal: `dotnet run --project src/PumpTelemetry.Dashboard`

  In another:

  ```bash
  curl -s localhost:5080/api/state
  # {"running":true,"devices":["pump-1","pump-2","pump-3","pump-4"],"pressureThreshold":100,"silenceTimeoutSeconds":5,"capacity":50,"consumerDelayMs":0}
  curl -sN --max-time 3 localhost:5080/api/events | head -5      # lines starting with: data: {"type":"message-handled"
  curl -s -o /dev/null -w "%{http_code}\n" -X POST localhost:5080/api/devices/pump-1/faults/spike   # 202
  curl -s -o /dev/null -w "%{http_code}\n" -X POST localhost:5080/api/devices/pump-9/faults/spike   # 404
  curl -s -o /dev/null -w "%{http_code}\n" -X POST localhost:5080/api/consumer/delay -H 'Content-Type: application/json' -d '{"milliseconds":5000}'   # 400
  curl -s -o /dev/null -w "%{http_code}\n" -X POST localhost:5080/api/run/stop    # 204
  curl -s -o /dev/null -w "%{http_code}\n" -X POST localhost:5080/api/run/stop    # 409
  curl -s -o /dev/null -w "%{http_code}\n" -X POST localhost:5080/api/run/start   # 204
  ```

  Then Ctrl+C the host. Expected: it exits without an error.

- [ ] **Step 4: Run all tests and commit**

  ```bash
  dotnet test
  git add src/PumpTelemetry.Dashboard/DashboardHost.cs
  git commit -m "Serve the event stream and the controls over local HTTP"
  ```

---

### Task 8: UI scaffold, event types, and reducer

**Files:**
- Create: `ui/` with `npm create vite@latest ui -- --template react-ts`, then delete the template's demo content (`src/App.css`, `src/assets/`, `public/vite.svg`, the counter in `App.tsx`)
- Modify: `ui/vite.config.ts` (proxy `/api` to `http://localhost:5080`; Vitest `environment: 'node'`), `ui/package.json` (add `vitest` as a dev dependency and `"test": "vitest run"`)
- Create: `ui/src/events.ts`, `ui/src/state.ts`
- Test: `ui/src/state.test.ts`

**Interfaces:**
- Produces in `events.ts`: TypeScript types mirroring Task 5's JSON exactly (camelCase), as a discriminated union `DashboardEvent` on `type`, plus `ServerState` mirroring `SessionState`. `AlertType` is `'pressureHigh' | 'outOfOrder' | 'deviceSilent'`, `ShutdownStep` is `'cancelRequested' | 'producersStopped' | 'writerCompleted' | 'consumerDrained'`, `Fault` is `'pressureSpike' | 'sequenceSwap' | 'silence'`.
- Produces in `state.ts`:

  ```ts
  export const PRESSURE_HISTORY = 30
  export const ALERT_HISTORY = 100

  export interface PumpState { deviceId: string; lastReading?: ReadingDto; pressures: number[] }
  export interface ScreenState {
    connected: boolean
    running: boolean
    pressureThreshold: number
    silenceTimeoutSeconds: number
    capacity: number
    consumerDelayMs: number
    pumps: PumpState[]
    channelDepth: number
    lastHandled?: { kind: 'reading' | 'tick'; deviceId?: string; waitedMs: number }
    handledCount: number            // increments per message-handled; components key animations on it
    detector: DeviceDto[]
    alerts: AlertDto[]              // newest first
    stats: StatsDto
    shutdownSteps: ShutdownStep[]
    failure?: string
  }
  export type Action =
    | { type: 'server-state'; state: ServerState }
    | { type: 'disconnected' }
    | DashboardEvent

  export const initialState: ScreenState
  export function reduce(state: ScreenState, action: Action): ScreenState
  ```

**Reducer rules:**
- `server-state`: `connected` true; copy the settings and `running`; reset `pumps` to one empty entry per device, and clear `detector`, `alerts`, `stats`, `shutdownSteps`, `failure`, `lastHandled`, `channelDepth`, `handledCount`.
- `disconnected`: `connected` false, nothing else changes.
- `run-started`: same reset as `server-state` with `running` true, taking settings from the event.
- `message-handled`: update `channelDepth`, `detector`, `stats`, `lastHandled`, `handledCount + 1`; prepend the event's alerts (keeping their order) and cap at `ALERT_HISTORY`; for a reading, set that pump's `lastReading` and append its pressure, capped at `PRESSURE_HISTORY` by dropping the oldest. A reading for a device not in `pumps` adds a pump.
- `reading-dropped`: `stats.readingsDropped = droppedTotal`.
- `consumer-delay-changed`: set `consumerDelayMs`.
- `shutdown-step`: append the step.
- `run-stopped`: `running` false; `stats` from the event when present; `failure` from the event when present.
- `fault-requested`: state unchanged (the button gives its own feedback).
- The reducer never mutates its input.

- [ ] **Step 1: Scaffold, strip the demo, add Vitest and the proxy.** Confirm `npm run build` succeeds in `ui/`.

- [ ] **Step 2: Write the failing tests in `state.test.ts`**, one `it` per rule above, each asserting the exact resulting state with `toEqual`. They include:

  - `loading server state clears everything from the previous run`: start from a state with alerts, shutdown steps, a failure, and pump history; after `server-state` those are empty and `pumps` has four empty entries.
  - `a reading updates its pump and appends its pressure`
  - `pressure history keeps the newest 30` (feed 31 readings with pressures 1 to 31; `pressures` equals 2 to 31)
  - `alerts are newest first and capped at 100` (feed 101 single-alert events; length 100, first is the last one fed)
  - `a tick updates the detector and depth but no pump`
  - `a dropped reading updates only the dropped total`
  - `shutdown steps accumulate in order`
  - `run stopped with a failure keeps the last stats and records the failure`
  - `run started resets the screen and marks it running`
  - `disconnected only clears the connected flag`
  - `the input state is not mutated` (deep-freeze the input, dispatch each action type, no throw)

- [ ] **Step 3: Run them and confirm they fail**

  Run: `cd ui && npm test`
  Expected: FAIL, `reduce` not exported.

- [ ] **Step 4: Write `events.ts` and `state.ts`.**

- [ ] **Step 5: Run the tests and the type check**

  Run: `cd ui && npm test && npm run build`
  Expected: all tests pass, build succeeds with no type errors.

- [ ] **Step 6: Commit**

  ```bash
  git add ui
  git commit -m "Add the React app shell and the reducer that folds events into screen state"
  ```

  Check `git status` first: `ui/node_modules` and `ui/dist` must not be staged (the root `.gitignore` already covers both).

---

### Task 9: UI stream, components, and layout

**Files:**
- Create: `ui/src/api.ts`, `ui/src/explanations.ts`, `ui/src/index.css` (replace the template's)
- Create: `ui/src/components/PumpCard.tsx`, `ChannelView.tsx`, `ConsumerView.tsx`, `DetectorTable.tsx`, `AlertFeed.tsx`, `StatsBar.tsx`, `ShutdownTimeline.tsx`, `ExplainPanel.tsx`
- Modify: `ui/src/App.tsx`
- Test: `ui/src/explanations.test.ts`

**Interfaces:**
- Consumes: `reduce`, `initialState`, `ScreenState`, `Action` (Task 8); the HTTP API (Task 7).
- Produces in `api.ts`:

  ```ts
  export function connect(dispatch: (action: Action) => void): () => void   // returns a disconnect function
  export function requestFault(deviceId: string, kind: 'spike' | 'swap' | 'silence'): Promise<string | null>
  export function setConsumerDelay(milliseconds: number): Promise<string | null>
  export function stopRun(): Promise<string | null>
  export function startRun(): Promise<string | null>
  ```

  Each control function resolves to `null` on success or to the response's text (or `"The dashboard host is not reachable"` when the request itself fails) on failure. `connect` opens `new EventSource('/api/events')`; on `open` it fetches `/api/state` and dispatches `server-state`; on `message` it parses and dispatches the event; on `error` it dispatches `disconnected`.

- Produces in `explanations.ts`:

  ```ts
  export type ComponentKey = 'pumps' | 'ticks' | 'channel' | 'consumer' | 'detector' | 'alerts' | 'stats' | 'shutdown'
  export interface Explanation { title: string; what: string; why: string; tryIt: string; source: string }
  export const explanations: Record<ComponentKey, Explanation>
  ```

  `source` is a repository path such as `src/PumpTelemetry/Pipeline/TelemetryPipeline.cs`. Write the text from `README.md`, `Architecture.md`, and the "Alert behavior" section of `CLAUDE.md`, in plain words, three sentences or fewer per field. `tryIt` names a control on the page and what to watch for.

**Screen behavior:**
- Layout follows the diagram in the spec: a row of pump cards plus a "ticks" card on the left, then Channel, Consumer, Detector state, Alerts, with Stats and the shutdown timeline beneath. One screen at 1280 px wide, no scrolling except inside the alert feed.
- `PumpCard`: device id, last pressure to one decimal (red when above `pressureThreshold`), sequence number, an inline SVG polyline of `pressures` with a horizontal line at the threshold, and three buttons (Spike, Swap sequence, Go silent). Buttons are disabled when not running.
- `ChannelView`: a bar filled to `channelDepth / capacity`, the text `12 / 50`, and the dropped total, which flashes when it changes.
- `ConsumerView`: the last handled message (`reading from pump-2` or `tick`), `waited 3 ms`, and a range input from 0 to 2000 in steps of 100 that calls `setConsumerDelay` on change.
- `DetectorTable`: one row per device with highest sequence, quiet seconds to one decimal, and a marker when `silenceAlerted`. A row whose quiet time is above `silenceTimeoutSeconds` is highlighted.
- `AlertFeed`: newest first, each line showing time, type, device, detail, colored by type.
- `StatsBar`: the four totals.
- `ShutdownTimeline`: the four steps in order, each lit once it is in `shutdownSteps`, with a Stop button while running and a Start button when stopped. Shows `failure` when set.
- `ExplainPanel`: every box has a small "?" button. Clicking it opens a side panel with that component's `title`, `what`, `why`, `tryIt`, and `source`. One panel at a time, with a close button.
- A moving dot along each arrow is a CSS animation, restarted by using `handledCount` as the React `key`. Respect `prefers-reduced-motion`.
- A banner at the top when `connected` is false: "Not connected. Start the host with: dotnet run --project src/PumpTelemetry.Dashboard".
- A control that returns an error string shows it beside that control until the next action.
- Semantic elements and real `<button>`s with text labels. Color is never the only signal: the threshold breach, the silence flag, and each alert type also have text.

- [ ] **Step 1: Write the failing test `explanations.test.ts`**

  - `every component has a complete explanation`: for each of the eight keys, all five fields are non-empty strings.
  - `every source file exists`: for each explanation, `fs.existsSync(path.resolve(__dirname, '../..', source))` is true.

- [ ] **Step 2: Run it and confirm it fails**

  Run: `cd ui && npm test`
  Expected: FAIL, cannot find `./explanations`.

- [ ] **Step 3: Write `explanations.ts`, `api.ts`, the components, `App.tsx`, and `index.css`.**

- [ ] **Step 4: Run tests, type check, and lint**

  Run: `cd ui && npm test && npm run build && npm run lint`
  Expected: all pass, no type errors, no lint errors.

- [ ] **Step 5: Check it in the browser**

  Start `dotnet run --project src/PumpTelemetry.Dashboard` and `npm run dev`, open `http://localhost:5173`, and confirm each of these:

  1. Pump cards and the detector table update several times a second, and alerts appear.
  2. Spike on pump-1 produces a `pressureHigh` alert for pump-1 within a second.
  3. Swap sequence on pump-1 produces one `outOfOrder` alert for pump-1.
  4. Go silent on pump-1 shows its quiet time climbing past 5.0 s, then one `deviceSilent` alert, then the flag clears when it sends again.
  5. Consumer delay at 500 ms fills the channel bar to 50 / 50, the dropped total climbs, and "waited" grows into seconds. Back to 0 and the bar empties.
  6. Stop lights the four shutdown steps in order and the final totals stay on screen. Start brings a fresh run with cleared alerts.
  7. Stop the host with Ctrl+C: the "Not connected" banner appears. Start it again: the page recovers without a reload.
  8. Each "?" opens its explanation.

- [ ] **Step 6: Commit**

  ```bash
  git add ui
  git commit -m "Show the live pipeline with controls and explanations"
  ```

---

### Task 10: Usage notes and final verification

**Files:**
- Create: `docs/learning-ui.md`

**Content of `docs/learning-ui.md`:** what the UI is for (one paragraph), the two commands to run it, a table of every control with what to watch when you use it (the eight checks from Task 9 Step 5, reworded as things to try), the list of hooks added to the core app with one line each on why, and a note that this branch is a local study branch that is not merged.

- [ ] **Step 1: Write the document.**

- [ ] **Step 2: Full verification from a clean build**

  ```bash
  dotnet build        # expected: 0 Warning(s), 0 Error(s)
  dotnet test         # expected: 89 passed, 0 failed
  cd ui && npm test && npm run build && npm run lint && cd ..
  dotnet run --project src/PumpTelemetry   # 15 seconds, Ctrl+C: output unchanged from main
  git diff main --stat -- README.md Architecture.md Tasks.md CLAUDE.md   # expected: empty
  git log main..learning-ui --format=%B | grep -nE "#[0-9]"   # expected: no output (no task or pull request numbers)
  git status -sb      # expected: on learning-ui, no upstream, clean after the commit below
  ```

- [ ] **Step 3: Commit**

  ```bash
  git add docs/learning-ui.md
  git commit -m "Describe how to run and use the learning UI"
  ```
