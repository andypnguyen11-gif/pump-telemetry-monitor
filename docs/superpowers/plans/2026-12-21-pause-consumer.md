# Pause the Consumer Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A Pause button beside Stop in the learning UI that stops the consumer from reading the channel, and resumes it when pressed again.

**Architecture:** The pause lives entirely in the dashboard project. `EventBroadcaster` already slows the consumer by making it wait in `OnMessageHandledAsync`; a pause is the same hold with no time limit, released by a resume. `MonitorSession` owns the control, publishes a `consumer-pause-changed` event, and releases the pause whenever the run's shutdown token is cancelled. The React reducer folds the event into a `consumerPaused` flag that the Shutdown order box uses for its button and status text.

**Tech Stack:** .NET 10, ASP.NET Core minimal API, xUnit, `FakeTimeProvider`; React, TypeScript, Vitest.

**Spec:** None. The design was agreed in conversation and is recorded in the next section.

## Design decisions

- **What pause means.** The consumer finishes the message it is handling, then waits. The pumps and the watchdog keep writing. The channel (capacity 50) fills in a few seconds and `DropOldest` discards the oldest messages, so readings, ticks, and the alerts they would have raised are lost. Nothing is printed to the console while paused.
- **What resume means.** The consumer carries on with whatever is in the channel, which is the newest 50 messages.
- **Expected side effect.** After a pause longer than 5 seconds, resuming can raise `DeviceSilent` alerts for pumps that never went silent, because their readings were dropped. This is the documented cost of `DropOldest` and is left as it is.
- **No change to `src/PumpTelemetry`.** The consumer loop, the detector, and the shutdown order stay as they are. The console app cannot be paused.
- **Stop while paused.** Stopping resumes first, the same way it resets the delay, so the drain finishes.
- **A new run starts unpaused.**
- **Pause and the delay are independent.** A paused consumer stays held when the delay runs out. A message released by a resume is not delayed again.

## Global Constraints

- Work on the local branch `learning-ui`. Do not push or merge unless asked.
- Nothing committed may describe the project as anything other than a standalone sample project.
- Commit messages and branch names carry no task or pull request numbers.
- No file under `src/PumpTelemetry` changes. `dotnet run --project src/PumpTelemetry` behaves exactly as before.
- Existing tests are not deleted, skipped, or weakened. All 90 C# tests and 48 UI tests keep passing.
- No new NuGet or npm packages.
- Nullable on and warnings as errors. `dotnet build` has zero warnings.
- Tests never wait in real time (`Task.Delay`, `Thread.Sleep`). Awaiting a task with the existing 10 second `Timeout` is the pattern.
- Each test has one exact expected result.
- Run `dotnet build` and `dotnet test` from the repository root, and `npm test`, `npm run build`, and `npm run lint` from `ui/`, before each commit.

## Review Focus

1. **Stop pressed while paused.** The consumer must be released or the shutdown never finishes. Pinned in Task 2 (`Stopping_while_paused_resumes_and_stops`).
2. **A run that fails by itself while paused.** A failing producer cancels the token and then awaits the held consumer. The release is tied to the token, not to `StopAsync`, so this path and Stop share one mechanism. A direct test would race the failure against the pause request, so it is covered by review of Task 2 Step 3 and by the Stop test, which exercises the same registration.
3. **Pause requested after the run has begun stopping.** It must be refused, or the consumer is held with nothing left to release it. Pinned in Task 2 (`Pausing_is_rejected_when_not_running`) and by the cancelled-token check in Step 3.
4. **The page is opened or reconnects while paused.** The button must read Resume. Pinned in Task 3 (`loading server state while paused shows it paused`).
5. **Pause pressed twice quickly.** The second request changes nothing and publishes no second event. Pinned in Task 2 (`Pausing_twice_publishes_one_event`).

---

## File map

| File | Status | Responsibility |
|---|---|---|
| `src/PumpTelemetry.Dashboard/EventBroadcaster.cs` | modify | `ConsumerPaused`: hold the consumer until resumed |
| `src/PumpTelemetry.Dashboard/DashboardEvents.cs` | modify | `ConsumerPauseChanged` event |
| `src/PumpTelemetry.Dashboard/MonitorSession.cs` | modify | `SetConsumerPaused`, release on shutdown, `SessionState.ConsumerPaused` |
| `src/PumpTelemetry.Dashboard/DashboardHost.cs` | modify | `POST /api/consumer/pause` and `/api/consumer/resume` |
| `tests/PumpTelemetry.Tests/EventBroadcasterTests.cs` | modify | Hold and release tests |
| `tests/PumpTelemetry.Tests/MonitorSessionTests.cs` | modify | Control, event, and shutdown tests |
| `ui/src/events.ts`, `ui/src/state.ts`, `ui/src/api.ts` | modify | Event type, `consumerPaused` flag, two requests |
| `ui/src/state.test.ts` | modify | Reducer tests |
| `ui/src/components/ShutdownTimeline.tsx`, `ui/src/App.tsx` | modify | Pause and Resume button, status text |
| `ui/src/explanations.ts`, `docs/learning-ui.md` | modify | What pausing shows |

---

### Task 1: The broadcaster can hold the consumer until resumed

**Files:**
- Modify: `src/PumpTelemetry.Dashboard/EventBroadcaster.cs`
- Test: `tests/PumpTelemetry.Tests/EventBroadcasterTests.cs`

**Interfaces:**
- Produces: `public bool ConsumerPaused { get; set; }` on `EventBroadcaster`. Setting `true` makes every later `OnMessageHandledAsync` return a task that completes only when the property is set to `false`. Setting `false` releases a callback that is being held. Setting the value it already has changes nothing.

- [ ] **Step 1: Write the failing tests** (append to `EventBroadcasterTests`)

```csharp
[Fact]
public async Task Pausing_holds_the_handled_callback_until_resumed()
{
    _broadcaster.ConsumerPaused = true;
    var held = _broadcaster.OnMessageHandledAsync(HandledTick()).AsTask();
    var completedBeforeTheResume = held.IsCompleted;

    _broadcaster.ConsumerPaused = false;
    await held.WaitAsync(Timeout);

    Assert.False(completedBeforeTheResume);
}

[Fact]
public async Task A_pause_outlasts_the_consumer_delay()
{
    _broadcaster.ConsumerDelayMilliseconds = 200;
    _broadcaster.ConsumerPaused = true;
    var held = _broadcaster.OnMessageHandledAsync(HandledTick()).AsTask();

    _clock.Advance(TimeSpan.FromMilliseconds(200));
    var completedAfterTheDelay = held.IsCompleted;
    _broadcaster.ConsumerPaused = false;
    await held.WaitAsync(Timeout);

    Assert.False(completedAfterTheDelay);
}

[Fact]
public void A_paused_consumer_still_publishes_the_message_it_handled()
{
    using var subscription = _broadcaster.Subscribe();
    _broadcaster.ConsumerPaused = true;

    _ = _broadcaster.OnMessageHandledAsync(HandledTick());
    _broadcaster.ConsumerPaused = false;

    Assert.Equal("message-handled", ReadOne(subscription).GetProperty("type").GetString());
}

[Fact]
public void After_a_resume_the_callback_completes_straight_away()
{
    _broadcaster.ConsumerPaused = true;
    _broadcaster.ConsumerPaused = false;

    Assert.True(_broadcaster.OnMessageHandledAsync(HandledTick()).IsCompletedSuccessfully);
}
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test --filter "FullyQualifiedName~EventBroadcasterTests"`
Expected: a build error, `EventBroadcaster` has no `ConsumerPaused`.

- [ ] **Step 3: Implement `ConsumerPaused` in `EventBroadcaster.cs`**

Keep a `TaskCompletionSource?` field that is non-null while paused, read and swapped with `Volatile` and `Interlocked` like `_delayChanged`. Create it with `TaskCreationOptions.RunContinuationsAsynchronously`, so a resume from a web request thread does not run the consumer's next step on that thread. In `OnMessageHandledAsync`, after `Publish`, return the paused task when there is one; otherwise fall through to the existing delay code unchanged. Update the class summary and the comment in `OnMessageHandledAsync` to mention the pause.

- [ ] **Step 4: Run to verify they pass**

Run: `dotnet build` then `dotnet test`
Expected: zero warnings, 94 passed.

- [ ] **Step 5: Commit**

```bash
git add src/PumpTelemetry.Dashboard/EventBroadcaster.cs tests/PumpTelemetry.Tests/EventBroadcasterTests.cs
git commit -m "Let the dashboard hold the consumer until it is resumed"
```

---

### Task 2: The session pauses and resumes, and the host exposes it

**Files:**
- Modify: `src/PumpTelemetry.Dashboard/DashboardEvents.cs`, `MonitorSession.cs`, `DashboardHost.cs`
- Test: `tests/PumpTelemetry.Tests/MonitorSessionTests.cs`

**Interfaces:**
- Consumes: `EventBroadcaster.ConsumerPaused` from Task 1.
- Produces:
  - `public sealed record ConsumerPauseChanged(bool Paused) : DashboardEvent("consumer-pause-changed");` JSON: `{"type":"consumer-pause-changed","paused":true}`.
  - `public bool SetConsumerPaused(bool paused)` on `MonitorSession`. Returns `false` when no run is active or the run's shutdown token is already cancelled. Returns `true` otherwise, and publishes `ConsumerPauseChanged` only when the value changed.
  - `SessionState` gains a last parameter `bool ConsumerPaused`, so `GET /api/state` returns `"consumerPaused": false`.
  - `POST /api/consumer/pause` and `POST /api/consumer/resume`: 204 on success, 409 with the text `The pipeline is not running.` otherwise. No request body.

- [ ] **Step 1: Write the failing tests** (append to `MonitorSessionTests`)

```csharp
private static bool Paused(JsonElement json) => json.GetProperty("paused").GetBoolean();

[Fact]
public async Task Pausing_publishes_the_change_and_shows_in_the_state()
{
    using var subscription = _broadcaster.Subscribe();
    var session = Session(Healthy());
    session.Start();

    var accepted = session.SetConsumerPaused(true);
    var changed = await ReadUntil(subscription, "consumer-pause-changed");
    var pausedState = session.GetState().ConsumerPaused;
    await session.StopAsync().WaitAsync(Timeout);

    Assert.True(accepted);
    Assert.True(Paused(changed));
    Assert.True(pausedState);
}

[Fact]
public async Task Resuming_lets_the_consumer_handle_messages_again()
{
    using var subscription = _broadcaster.Subscribe();
    var session = Session(Healthy());
    session.Start();
    session.SetConsumerPaused(true);

    session.SetConsumerPaused(false);
    await ReadUntil(subscription, "consumer-pause-changed", where: e => !Paused(e));
    var handledAfterTheResume = await ReadUntil(subscription, "message-handled");
    await session.StopAsync().WaitAsync(Timeout);

    Assert.Equal("message-handled", TypeOf(handledAfterTheResume));
    Assert.False(session.GetState().ConsumerPaused);
}

[Fact]
public async Task Pausing_twice_publishes_one_event()
{
    using var subscription = _broadcaster.Subscribe();
    var session = Session(Healthy());
    var seen = new List<JsonElement>();
    session.Start();

    session.SetConsumerPaused(true);
    var second = session.SetConsumerPaused(true);
    await session.StopAsync().WaitAsync(Timeout);
    await ReadUntil(subscription, "run-stopped", seen);

    Assert.True(second);
    Assert.Equal([true, false], seen.Where(e => TypeOf(e) == "consumer-pause-changed").Select(Paused));
}

[Fact]
public void Pausing_is_rejected_when_not_running()
{
    var session = Session(Healthy());

    Assert.False(session.SetConsumerPaused(true));
    Assert.False(session.GetState().ConsumerPaused);
}

[Fact]
public async Task Stopping_while_paused_resumes_and_stops()
{
    using var subscription = _broadcaster.Subscribe();
    var session = Session(Healthy());
    session.Start();
    await ReadUntil(subscription, "message-handled");
    session.SetConsumerPaused(true);

    var stopped = await session.StopAsync().WaitAsync(Timeout);
    var runStopped = await ReadUntil(subscription, "run-stopped");

    Assert.True(stopped);
    Assert.Equal(JsonValueKind.Null, runStopped.GetProperty("failure").ValueKind);
    Assert.False(session.GetState().ConsumerPaused);
}

[Fact]
public async Task A_new_run_starts_unpaused()
{
    using var subscription = _broadcaster.Subscribe();
    var session = Session(Healthy());
    session.Start();
    session.SetConsumerPaused(true);
    await session.StopAsync().WaitAsync(Timeout);
    await ReadUntil(subscription, "run-stopped");

    session.Start();
    var handled = await ReadUntil(subscription, "message-handled");
    await session.StopAsync().WaitAsync(Timeout);

    Assert.Equal("message-handled", TypeOf(handled));
}
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test --filter "FullyQualifiedName~MonitorSessionTests"`
Expected: a build error, `MonitorSession` has no `SetConsumerPaused`.

- [ ] **Step 3: Implement**

- `DashboardEvents.cs`: add `ConsumerPauseChanged` after `ConsumerDelayChanged`.
- `MonitorSession.SetConsumerPaused(bool paused)`: under `_gate`, return `false` when `_run is null || _run.Shutdown.IsCancellationRequested`; when `broadcaster.ConsumerPaused` differs from `paused`, set it and publish `ConsumerPauseChanged(paused)`; return `true`.
- Release on shutdown: in `Start`, after creating the run, register a callback on `run.Shutdown.Token` that takes `_gate` and, when the broadcaster is paused, sets `ConsumerPaused = false` and publishes `ConsumerPauseChanged(false)`. The callback runs for a Stop (on the thread already holding `_gate`, which `Lock` allows) and for a run that fails by itself (on a pipeline thread). Add a comment that says why the release hangs off the token: a failing run cancels it too, and then waits for the consumer. Share the "set and publish" lines between this callback and `SetConsumerPaused` in one private method.
- `SessionState`: add `bool ConsumerPaused` last, filled from `broadcaster.ConsumerPaused` in `GetState`.
- `DashboardHost.cs`: add the two endpoints beside `/api/consumer/delay`, in the style of `/api/run/stop`.

- [ ] **Step 4: Run to verify they pass**

Run: `dotnet build` then `dotnet test`
Expected: zero warnings, 100 passed.

- [ ] **Step 5: Smoke the endpoints against a running host**

Run the host (`dotnet run --project src/PumpTelemetry.Dashboard`), then:

```bash
curl -s -o /dev/null -w "%{http_code}\n" -X POST http://localhost:5180/api/consumer/pause   # 204
curl -s http://localhost:5180/api/state                                                     # "consumerPaused":true
curl -s -o /dev/null -w "%{http_code}\n" -X POST http://localhost:5180/api/consumer/resume  # 204
```

- [ ] **Step 6: Commit**

```bash
git add src/PumpTelemetry.Dashboard tests/PumpTelemetry.Tests/MonitorSessionTests.cs
git commit -m "Pause and resume the consumer from the dashboard host"
```

---

### Task 3: The page has a Pause button beside Stop

**Files:**
- Modify: `ui/src/events.ts`, `ui/src/state.ts`, `ui/src/api.ts`, `ui/src/components/ShutdownTimeline.tsx`, `ui/src/App.tsx`, `ui/src/explanations.ts`, `docs/learning-ui.md`
- Test: `ui/src/state.test.ts`

**Interfaces:**
- Consumes: the `consumer-pause-changed` event, `consumerPaused` in `GET /api/state`, and the two endpoints from Task 2.
- Produces:
  - `events.ts`: `interface ConsumerPauseChanged { type: 'consumer-pause-changed'; paused: boolean }` added to the `DashboardEvent` union; `consumerPaused: boolean` on `ServerState`.
  - `state.ts`: `consumerPaused: boolean` on `ScreenState`, `false` in `initialState`.
  - `api.ts`: `pauseConsumer(): Promise<string | null>` and `resumeConsumer(): Promise<string | null>`.
  - `ShutdownTimeline` props gain `paused: boolean`.

- [ ] **Step 1: Write the failing tests** (in `state.test.ts`; add `consumerPaused: false` to the `serverState` fixture and to the two full-state `toEqual` expectations that list every field)

```ts
it('a consumer pause change is recorded', () => {
  expect(reduce(loaded, { type: 'consumer-pause-changed', paused: true }).consumerPaused).toBe(true)
})

it('a resume clears the paused flag', () => {
  const paused = reduce(loaded, { type: 'consumer-pause-changed', paused: true })

  expect(reduce(paused, { type: 'consumer-pause-changed', paused: false }).consumerPaused).toBe(false)
})

it('loading server state while paused shows it paused', () => {
  const state = reduce(initialState, { type: 'server-state', state: { ...serverState, consumerPaused: true } })

  expect(state.consumerPaused).toBe(true)
})

it('run started clears the paused flag', () => {
  const paused = reduce(loaded, { type: 'consumer-pause-changed', paused: true })

  const state = reduce(paused, {
    type: 'run-started',
    devices: ['pump-1'],
    pressureThreshold: 100,
    silenceTimeoutSeconds: 5,
    capacity: 50,
    consumerDelayMs: 0,
  })

  expect(state.consumerPaused).toBe(false)
})
```

- [ ] **Step 2: Run to verify they fail**

Run: `npm test` in `ui/`
Expected: the four new tests fail (`consumerPaused` is `undefined`), and the type check in `npm run build` fails.

- [ ] **Step 3: Implement the state and the requests**

Add the types listed under Interfaces. In `reduce`, handle `consumer-pause-changed`; take `consumerPaused` from the server state on `server-state`; set it `false` on `run-started`. `pauseConsumer` and `resumeConsumer` post to `/api/consumer/pause` and `/api/consumer/resume` with no body.

- [ ] **Step 4: Run to verify they pass**

Run: `npm test` in `ui/`
Expected: 52 passed.

- [ ] **Step 5: Add the button**

In `ShutdownTimeline.tsx`, while `running`, render a second button straight after Stop in the same `button-row`: label `Pause` when not paused and `Resume` when paused, `disabled={!connected}`, calling `run(pauseConsumer)` or `run(resumeConsumer)`. Give it `aria-pressed={paused}`. The status text reads `Paused` when running and paused, otherwise `Running` or `Stopped` as now. No Pause button while stopped. Pass `paused={state.consumerPaused}` from `App.tsx`.

- [ ] **Step 6: Update the explanations and the docs**

- `explanations.ts`, `consumer.tryIt`: add a sentence that Pause (in the Shutdown order box) holds the consumer completely, so the channel fills and drops.
- `docs/learning-ui.md`, "What is on the page": the Shutdown order row ends "with Stop, Pause, and Start."
- `docs/learning-ui.md`, "Things to try": add two rows after "Put the delay back to 0":
  - Press **Pause**: the consumer handles the message it is on and stops. The channel fills to 50, the dropped count climbs, and no new alerts appear.
  - Press **Resume**: the consumer carries on with the newest 50 messages. After a pause longer than 5 seconds, expect `DeviceSilent` alerts for pumps whose readings were dropped.
- `docs/learning-ui.md`, the Stop row: stopping also resumes a paused consumer.

- [ ] **Step 7: Verify everything and look at the page**

Run: `npm test`, `npm run build`, `npm run lint` in `ui/`; `dotnet build` and `dotnet test` at the root.
Expected: all clean, 52 UI tests and 100 C# tests pass.

With the host and `npm run dev` running, open `http://localhost:5173` and check: Pause sits beside Stop; pressing it changes the label to Resume and the status to Paused; the channel fills and the dropped count climbs; Resume drains the channel; Stop while paused lights all four shutdown steps; reloading the page while paused shows Resume.

- [ ] **Step 8: Commit**

```bash
git add ui/src docs/learning-ui.md
git commit -m "Add a Pause button that holds the consumer"
```
