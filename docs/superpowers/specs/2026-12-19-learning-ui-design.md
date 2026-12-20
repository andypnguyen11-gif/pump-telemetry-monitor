# Learning UI design

Date: 2026-12-19
Branch: `learning-ui` (local only, never pushed, never merged to `main`)

## Purpose

A browser view of the running Pump Telemetry Monitor, built so its owner can watch the real pipeline work and learn why it is shaped the way it is. It is a study tool for one person on one machine. It is not a product feature.

Success means that, with the UI open, you can:

- see readings and ticks move from the pumps, through the channel, to the single consumer, into the detector, and out as alerts
- see the detector's per-device state change as each message is handled
- trigger each alert type on demand instead of waiting for it
- slow the consumer, watch the channel fill, and watch `DropOldest` discard readings
- stop the app and watch the shutdown order happen step by step
- click any component and read what it does, why, and which source file holds it

## Constraints

- `main` is untouched. All work lives on `learning-ui`.
- The console app (`dotnet run --project src/PumpTelemetry`) behaves exactly as before. Every hook added to the core is optional and off by default.
- The existing tests are not deleted, skipped, or weakened.
- No NuGet packages are added to the app project. The dashboard project uses only the ASP.NET Core shared framework.
- The project rule "no UI, none should be added" is knowingly set aside on this branch only.

## Overview

```text
Browser (React, ui/)  <── SSE: /api/events ───  PumpTelemetry.Dashboard (ASP.NET Core minimal API)
                      ─── POST: controls ────▶          │ references
                                                        ▼
                                               PumpTelemetry (existing app, with optional hooks)
```

The dashboard host runs the same `Program.RunAsync` the console app runs. It passes an observer that turns what the consumer does into events, and sends those events to every connected browser.

## Changes to the core app (`src/PumpTelemetry`)

### 1. Pipeline observer

New interface `Pipeline/IPipelineObserver`. It has two implementations (the dashboard's, and a collecting one in the tests), which is its reason to exist.

```csharp
public interface IPipelineObserver
{
    // Called by the consumer after it has handled one message. The consumer awaits it before reading the next.
    ValueTask OnMessageHandledAsync(MessageHandled handled);

    // Called from a producer thread when DropOldest discards a reading.
    void OnReadingDropped(TelemetryReading reading);

    // Called by Program.RunAsync as each shutdown step completes.
    void OnShutdownStep(ShutdownStep step);
}
```

- `MessageHandled` is a record: the message, the alerts it produced, a snapshot of the detector's device state, and the channel depth (`Reader.Count`) at that moment.
- `ShutdownStep` is an enum: `CancelRequested`, `ProducersStopped`, `WriterCompleted`, `ConsumerDrained`.
- `TelemetryPipeline` takes an optional observer as a constructor parameter. With none, behavior is unchanged.
- The observer call sits inside the existing per-message `try`. An observer that throws is counted as a failed message and the loop carries on, the same as any other handling failure.
- Because the consumer awaits the observer, an observer that waits slows the consumer. That is how the "slow consumer" control works, and it needs no separate delay setting in the core.

### 2. Detector snapshot

`AlertDetector.Snapshot(long asOfTimestamp)` returns one `DeviceSnapshot(DeviceId, HighestSequence, QuietFor, SilenceAlerted)` per tracked device. `QuietFor` is the elapsed time between the device's last reading stamp and `asOfTimestamp`.

Only the consumer calls it, passing the stamp of the message it just handled. The "one consumer owns all alert state" rule still holds.

### 3. Fault requests on the simulator

`DeviceSimulator.RequestFault(DeviceFault fault)`, where `DeviceFault` is `PressureSpike`, `SequenceSwap`, or `Silence`.

- A request is applied once: `PressureSpike` and `SequenceSwap` by the next `NextReading()`, `Silence` by the next `NextDelay()`.
- One pending request per kind. Asking again before it is applied changes nothing.
- A requested fault and a scheduled fault (`PressureSpikeEvery` and so on) can both apply. Neither cancels the other.
- Requests arrive from web request threads while the simulator runs on its own task, so the pending flags are read and cleared with `Interlocked`. This is a second piece of shared state next to the dropped readings counter. It bends the "one exception" rule and is accepted on this branch.

### 4. `Program.RunAsync`

- A new overload takes ready-made `DeviceSimulator` instances (so the dashboard can keep them and call `RequestFault`), an optional observer, and a channel capacity. The existing overload builds the simulators and calls it, so the console app and `ProgramTests` are unaffected.
- `RunAsync` reports each shutdown step to the observer as it completes. The order of the steps themselves does not change.

## Dashboard host (`src/PumpTelemetry.Dashboard`)

A new project using `Microsoft.NET.Sdk.Web`, added to `PumpTelemetry.slnx`, with the same nullable and warnings-as-errors settings. It listens on `http://localhost:5080` only.

The architecture rules about locks and concurrent collections describe the core pipeline. This project serves several browser connections at once, so it may use a concurrent collection for its list of connected clients.

### Components

- **`MonitorSession`** owns one run at a time: the four device profiles (the same four as the console app), the simulators, the `CancellationTokenSource`, and the task returned by `Program.RunAsync`. It exposes `Start()`, `StopAsync()`, `RequestFault(deviceId, fault)`, and `SetConsumerDelay(TimeSpan)`. Channel capacity is 50 so drops appear within seconds of slowing the consumer.
- **`EventBroadcaster`** implements `IPipelineObserver`. It maps each callback to a JSON event and writes it to every client. Alerts reach the browser inside `message-handled`, and the session passes a `ConsoleAlertSink` so the terminal still prints each alert. Each client has its own bounded channel with `DropOldest`, so a stalled browser tab cannot slow the pipeline. After mapping a handled message it awaits the current consumer delay, if any, through `TimeProvider`.
- **Endpoints** are thin wrappers over those two classes.

### HTTP API

| Method and path | Purpose | Errors |
|---|---|---|
| `GET /api/events` | Server-Sent Events stream | |
| `GET /api/state` | Run status, device profiles, alert options, channel capacity, consumer delay | |
| `POST /api/devices/{id}/faults/{kind}` | Request `spike`, `swap`, or `silence` on one device | 404 unknown device or kind, 409 not running |
| `POST /api/consumer/delay` | Body `{ "milliseconds": n }`, 0 to 2000 | 400 out of range |
| `POST /api/run/stop` | Run the shutdown order | 409 not running |
| `POST /api/run/start` | Start a fresh run | 409 already running |

### Events

Every event is a JSON object with a `type` field.

| `type` | Sent when | Main fields |
|---|---|---|
| `run-started` | A run begins | devices, pressure threshold, silence timeout, capacity |
| `message-handled` | The consumer has handled a reading or a tick | kind, reading (if any), ms waited in channel, alerts, device snapshots, channel depth, stats |
| `reading-dropped` | `DropOldest` discards a reading | device, sequence number, dropped total |
| `fault-requested` | A fault button is accepted | device, fault |
| `consumer-delay-changed` | The delay is set | milliseconds |
| `shutdown-step` | Each shutdown step completes | step |
| `run-stopped` | The run has ended | final stats, failure message if the run failed |

Pump cards update when a reading is handled, not when it is written. With a slow consumer they lag, and the "waited in channel" figure shows by how much. That lag is part of what the UI teaches.

## React app (`ui/`)

Vite, React, and TypeScript, with plain CSS and no component library. The Vite dev server proxies `/api` to `http://localhost:5080`.

### Layout

```text
[pump-1] ─┐                                    ┌─ Detector state ──────┐
[pump-2] ─┤   ┌─ Channel ─┐   ┌─ Consumer ─┐   │ device  seq  quiet  ⚑ │   ┌─ Alerts ─┐
[pump-3] ─┼──▶│ ▓▓▓░░ 12/50│──▶│ handling…  │──▶│ pump-1  41   0.2s     │──▶│ feed     │
[pump-4] ─┤   │ dropped: 0 │   │ delay: 0ms │   │ pump-4  25   5.6s   ● │   └──────────┘
[ticks ] ─┘   └────────────┘   └────────────┘   └───────────────────────┘
[ stats: processed / alerts / dropped / failed ]      [ shutdown timeline ]
```

### Modules

| File | Responsibility |
|---|---|
| `src/events.ts` | TypeScript types for the events and for `/api/state` |
| `src/state.ts` | Pure reducer: folds one event into the screen state. Keeps the last 30 pressures per pump and the last 100 alerts |
| `src/api.ts` | Opens the `EventSource`, sends the control `POST`s |
| `src/explanations.ts` | The text for the explain panel: what, why, and source file for each component |
| `src/components/PumpCard.tsx` | Last pressure, sequence number, pressure history line, three fault buttons |
| `src/components/ChannelView.tsx` | Depth bar against capacity, dropped count |
| `src/components/ConsumerView.tsx` | Message being handled, ms it waited, delay slider |
| `src/components/DetectorTable.tsx` | One row per device: highest sequence, quiet time, silence flag |
| `src/components/AlertFeed.tsx` | Newest alerts first, colored by type |
| `src/components/StatsBar.tsx` | The four totals |
| `src/components/ShutdownTimeline.tsx` | The four shutdown steps, lit as they complete, with Stop and Start buttons |
| `src/components/ExplainPanel.tsx` | Side panel shown when a component is clicked |
| `src/App.tsx` | Wires the reducer, the stream, and the layout |

Messages moving along the arrows are CSS animations started by each `message-handled` event.

### Error handling

- If the stream disconnects, a banner says so. `EventSource` reconnects by itself, and on reconnect the app reloads `/api/state` and clears stale screen state.
- A control `POST` that fails shows its status and message next to the control that sent it.
- If the dashboard host is not running, the page shows the command that starts it.

## Testing

Existing rules apply: no real waiting, one exact expected result per test.

**Core (xUnit, existing test project)**

- The observer receives one `MessageHandled` per message, with the alerts and the device snapshot that message produced.
- The consumer does not read the next message until the observer's task completes (driven by a `TaskCompletionSource`, no delay).
- An observer that throws is counted as one failed message and the loop continues.
- `OnReadingDropped` fires once per dropped reading.
- `Snapshot` returns exact values for sequence, quiet time, and the silence flag, using `FakeTimeProvider`.
- `RequestFault`: each fault applies exactly once, through `NextReading()` and `NextDelay()`.
- `RunAsync` reports the four shutdown steps in order.

**Dashboard (xUnit, existing test project, which gains a reference to the dashboard project)**

- `EventBroadcaster` maps each callback to the expected JSON.
- A client that never reads does not block the broadcaster.
- `MonitorSession`: starting twice and stopping when stopped are rejected, and a fault for an unknown device is rejected.

No HTTP level tests. The endpoints are one line wrappers, and testing them would need an extra package.

**UI (Vitest)**

- Reducer tests: each event type produces the exact expected state, including the history and alert caps and the reset on `run-started`.

Vitest is the one new test dependency. The UI's logic is TypeScript, so xUnit cannot cover it.

## Running it

```bash
dotnet run --project src/PumpTelemetry.Dashboard   # terminal 1
cd ui && npm install && npm run dev                # terminal 2, then open http://localhost:5173
```

## Documentation

`docs/learning-ui.md` on this branch explains how to run the UI and what each control shows. `README.md`, `Architecture.md`, `Tasks.md`, and `CLAUDE.md` stay as they are on `main`, since this branch is not meant to merge.

## Out of scope

- Editing thresholds or timeouts live, adding or removing pumps, pause, and single-step
- Recording and replaying runs
- Authentication, persistence, deployment, a production build served by the host
- Mobile layout
