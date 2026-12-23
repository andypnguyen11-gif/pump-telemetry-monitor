# Learning UI

A browser page that shows Pump Telemetry Monitor running, so you can watch the pipeline work and see why it is built the way it is. It runs the same code as the console app: the same simulators, channel, consumer, detector, and shutdown order.

The page and the host that serves it are separate from the core app. The core keeps its rule of no UI, network, or database; the host is where those live.

## Run it

You need the .NET 10 SDK and Node.js.

```bash
# terminal 1: the pipeline, with a local web endpoint on http://localhost:5180
dotnet run --project src/PumpTelemetry.Dashboard

# terminal 2: the page
cd ui
npm install      # first time only
npm run dev      # then open http://localhost:5173
```

Or run it in a container, which needs only Docker:

```bash
docker compose up --build   # then open http://localhost:8080
```

Press Ctrl+C in each terminal to stop. The first terminal prints the same alert lines the console app prints.

The console app is unchanged and still runs by itself: `dotnet run --project src/PumpTelemetry`.

## What is on the page

The page has two views, chosen at the top. **Pipeline** follows one message at a time through the app. **Operations** shows how the pumps and the alerting have been doing over time. The address says which is open (`#operations`), so either can be linked to.

A bar stays at the top of both views. It answers the two questions a visitor has first: is the pipeline running (Live, Paused, Stopped, or Not connected), and is anything wrong (All clear, or how many critical and warning alerts are active and how many are still to acknowledge). Pressing the alert summary opens the Pipeline view at the Active alerts box.

### Pipeline

Data flows from the pumps, through the channel and the consumer, to the alerts. On a wide screen that is left to right; on a narrow one the boxes stack in the same order.

| Box | What it shows |
|---|---|
| Pump hall | The four pumps in 3D, each moved by its own last reading: the impeller turns while the motor draws current, particles in the pipes move at the speed of the flow, the bearing housing glows with temperature, the skid shakes with vibration, and the gauge needle follows pressure. The beacon shows the pump's most severe active alert and flashes until it is acknowledged. Drag to look around. Click a pump, or use the buttons, to look closer. |
| Producers | Four pumps and the silence watchdog. Each pump card has its tag and name, whether the pump is Normal, Warning, or Critical (its most severe active alert, also the color of the card's edge), its last pressure beside a line of its last 30 pressures with the alert threshold drawn across it, then flow, vibration, bearing temperature, motor current, and sequence number. The fault buttons are in two labelled rows: the three that act on one reading, and the four machine faults. |
| Channel | How many messages are waiting, out of a capacity of 50, and how many readings have been dropped. |
| Consumer | The message it handled last, how long that message waited in the channel, and a slider that slows it down. |
| Totals | Readings processed, alerts raised, readings dropped, messages failed. |
| Active alerts | The conditions that hold right now, critical first, one row per pump and condition, each with an Acknowledge button. A row stays until its condition clears. |
| Detector state | What the detector knows about each device: highest sequence number seen, how long it has been quiet, and whether a silence alert is out. |
| Alerts | The newest alerts first, the same text the console prints. The color on each badge is the alert's severity. A pressure alert at or above 130 psi is drawn in red. |
| Storage | Shown when the host has a database: readings stored, alerts stored, and rows it could not store. Faded alerts in the list were read back from the database. |
| Shutdown order | The four steps of stopping, lit as they happen, with Stop, Pause, and Start. |

Every box has a "?" button. It opens a short note on what the component does, why it is built that way, something to try, and which source file to read. The note takes the keyboard when it opens, and Escape closes it and puts the keyboard back on the "?" that opened it.

### How the page is drawn

The look follows a few rules, most of them borrowed from how control room screens are designed (ISA-101) and from the accessibility guidelines (WCAG 2.2):

- **Color means something is wrong.** The page is neutral grays with one blue for data. Green, amber, and red appear only to mark a state, so an alert is the most colorful thing on the screen.
- **A state is never color alone.** Every status has a word and a shape beside its color: `● Normal`, `◆ Warning`, `▲ Critical`.
- **The numbers lead.** A value is large and its unit is small and gray. Figures use digits of equal width, so a changing number does not shift its neighbors.
- **Controls are quieter than readings.** The fault buttons are small and grouped under a label, so a pump card reads as a reading first.
- **Both color schemes are tuned.** The status colors are darker on the light scheme than on the dark one, so they carry the same weight on white.
- **Nothing is too small to press.** Every button is at least 24 pixels high.

`ui/src/status.ts` works out what the bar and the pump cards say (running or not, the alert counts, each pump's state). It is pure and tested, like the other logic behind the page.

### Operations

| Box | What it shows |
|---|---|
| Alert scorecard | How well the alerting has worked since the host started: how many trend warnings came true, how much notice they gave, how long alerts waited to be acknowledged, how many are waiting now, and how long a condition lasted. |
| Headroom | For each pump, how far each measurement is from its critical limit as a percentage of the limit, and which one is closest. A pump under 15% is marked close and its bar turns amber, and one at or past a limit is marked past. |
| Trends | A chart of pressure, vibration, bearing temperature, and flow for each pump over the last 5 minutes, 30 minutes, or 2 hours. The dashed lines are the limits and the marks along the top are the alerts. Point at a chart for a tooltip with the time, the value, how far it is from each limit as a percentage of that limit (or that it is past it), and the alerts raised in that stretch of time, with repeats counted on one line. Each pump has its machine fault buttons here too. |

How the charts get their data:

- **Earlier readings come from Postgres**, through `GET /api/history`. The database thins them to about 240 points a pump, so the answer is the same size at any time span.
- **A point is the worst value of its stretch of time, not the average:** the highest pressure, temperature, and vibration and the lowest flow. A one reading spike is still there at the two hour span.
- **Live readings are added from the event stream** the page already has, into the same stretches. With no database the charts simply start when the page was opened.
- **A gap in a line is real.** A pump that sent nothing leaves a hole, not a straight stroke across time nobody measured.
- **The charts are hand drawn SVG.** There is no chart library. The arithmetic is in `ui/src/operations` (`history.ts`, `chart.ts`, `headroom.ts`), which is pure and tested, and the components only draw.

The scorecard is worked out in the host by `AlertInsights`, which watches what the detector reports. A trend warning followed by its critical alert is a hit, and the time between them is the notice it gave. A warning with no such alert after 30 seconds is a miss.

## The public demo

With `DEMO_MODE=true` the host is safe to leave open to anyone. The controls still work, but the host undoes what a visitor leaves behind: a paused consumer resumes after 30 seconds, a stopped run restarts after 15 seconds, and a slowed consumer returns to full speed after a minute. One address can make 30 control requests in any ten seconds. The page shows a notice saying so.

## Things to try

| Do this | Watch for |
|---|---|
| Press **Spike** on a pump | One `PressureHigh` alert for that pump, and a red dot on its pressure line. Every reading above 100 alerts. There is no cooldown. |
| Press **Swap sequence** on a pump | The pump sends its next two readings in the wrong order. The detector's highest sequence jumps ahead, then the late reading raises one `OutOfOrder` alert. The highest sequence does not move back. |
| Press **Blocked discharge** on a pump | Over about 20 seconds its pressure climbs while flow and motor current fall, as the pump is pushed up its curve. A `TrendWarning` arrives after about 6 seconds, saying when pressure will pass 100 psi. `PressureHigh` alerts start about 10 seconds later, when it does, and `FlowLow` follows. Then the pump trips: everything drops to zero, and 13 seconds later it restarts healthy. |
| Press **Bearing wear** on a pump | Vibration creeps up for most of a minute, from 1 to 9 mm/s. Bearing temperature only starts to move in the second half. The alerts tell the story in order: a vibration warning, a trend warning for vibration and one for temperature, the temperature warning, then both critical alerts. The pump trips at 100 °C and restarts 15 seconds later. |
| Press **Cavitation** on a pump | Pressure and flow sag by about a fifth and jump around from reading to reading, and vibration rises to 6 mm/s. It recovers after 45 seconds. |
| Press **Dry run** on a pump | Pressure and flow fall to nothing within 4 seconds and the motor current drops to a third. The bearing heats steadily until the pump trips. |
| Click a pump in the pump hall, then press **Dry run** on its card | The particles thin out and stop, the skid starts to shake, the bearing begins to glow, and after 42 seconds the motor trips and the impeller coasts to a stop. Five seconds later it restarts. |
| Press **Acknowledge** on an active alert | The row loses its color and says acknowledged, for every visitor. The pump's beacon in the pump hall stops flashing. It stays that way until the condition clears. The next time the condition happens it starts unacknowledged. |
| Press **Go silent** on a pump | Its quiet time climbs. Just after it passes 5.0 s, the next tick raises one `DeviceSilent` alert and the flag turns on. The flag clears when the pump sends again. |
| Move **Delay per message** to 500 ms | The channel fills, the dropped count climbs, and "waited" grows to several seconds. The pumps keep writing at full speed. That is `DropOldest`. A full channel usually reads 49 of 50, because the count is taken just after the consumer removed a message. |
| Leave the consumer slowed for a minute | `DeviceSilent` alerts start to appear for pumps that never went silent. Waiting in the channel does not distort the silence check, because quiet time is measured between the stamps on the messages. Dropping does: a dropped reading looks like silence, and a dropped tick delays the check. This is the real cost of `DropOldest` under sustained overload. |
| Press a fault button while the consumer is slowed | Often nothing shows. The reading that carried the fault was dropped before the consumer reached it. |
| Put the delay back to 0 | The channel drains and the pump cards catch up. |
| Press **Pause** | The consumer handles at most one more message and stops. The channel fills to 50, the dropped count climbs, and no new alerts appear. Nothing is printed in the host's terminal either. |
| Press **Resume** | The consumer carries on with the newest 50 messages. After a pause longer than 5 seconds, expect `DeviceSilent` alerts for pumps whose readings were dropped. |
| Trigger a spike, then reload the page (needs the database) | The alert is still listed, faded: it came back from Postgres. |
| Run `docker compose stop postgres` | Alerts keep arriving and nothing slows down. "Rows not stored" climbs. Start it again and storing resumes. |
| Press **Stop** | The four shutdown steps light up in order and the final totals stay on screen. Stopping also resets the delay to 0 and resumes a paused consumer, so the drain is quick. |
| Press **Start** | A fresh run with cleared alerts and totals. |
| Stop the host with Ctrl+C, then start it again | A "Not connected" banner appears, then the page recovers without a reload. |

One thing to know: the pump cards show the last reading the consumer **handled**, not the last one the pump wrote. With the consumer slowed, the cards lag behind the pumps by the "waited" time.

## The pump hall

The 3D view is in `ui/src/plant`, in three parts that each do one thing:

| File | What it does |
|---|---|
| `visuals.ts` | Pure functions that turn a reading and the active alerts into what to draw: running or not, flow as a fraction, bearing glow, shake, gauge angle, and the beacon. This is the only place that decides what a number means for the picture, and it is what the tests cover. |
| `PlantScene.ts` | The Three.js scene. It builds the pumps and pipes once, then each frame eases them toward the last values it was given. A rotor comes up to speed quickly and coasts down slowly, so a trip looks like one. |
| `PlantView.tsx` | The React component. It owns the scene's lifetime, passes it new values when the page's state changes, and offers the same pump selection as buttons for a keyboard. |

- **It is a view and nothing more.** It reads the same state as every other panel and sends nothing to the host, so it cannot disagree with the numbers.
- **It loads after the page.** Three.js is fetched as its own chunk, so the panels draw first.
- **It respects a request for less motion.** With `prefers-reduced-motion` the camera does not drift, the skid does not shake, and the beacon is steady.
- **It is optional.** A browser without WebGL gets a one line note in its place.
- **Vibration is drawn, not simulated.** Real vibration is far too fast and small to see, so the shake is a jitter whose size follows the reading.

## How it connects to the app

```text
Browser (ui/)  <── Server-Sent Events: /api/events ──  PumpTelemetry.Dashboard
               ─── POST: controls ──────────────────▶          │ references
                                                               ▼
                                                        PumpTelemetry (the app)
```

`src/PumpTelemetry.Dashboard` is a small ASP.NET Core project with three parts:

- `MonitorSession` starts and stops a run by calling the app's own `Program.RunAsync`.
- `EventBroadcaster` watches the pipeline and sends each thing it sees to the browser as JSON.
- `DashboardHost` is `Main` plus the HTTP endpoints.

The page keeps no state of its own. `ui/src/state.ts` is a pure function that folds each event into what the screen shows.

## Hooks added to the app

The app needed a few additions so something outside it could watch and poke it. Each is optional, and the console app behaves the same with or without them.

| Addition | Where | Why |
|---|---|---|
| `IPipelineObserver` | `Pipeline/` | Tells a watcher about each handled message, each dropped reading, and each shutdown step. The consumer awaits it, so a watcher that waits slows the consumer. That is how the delay slider and Pause work. |
| `AlertDetector.Snapshot` | `Alerts/` | A copy of the per-device state. Only the consumer calls it, so the detector's state still has one owner. |
| `AlertDetector.ActiveAlerts` | `Alerts/` | The conditions that hold right now, passed to the observer with each handled message. The host adds who has acknowledged what. |
| `DeviceSimulator.RequestFault` | `Simulation/` | Asks a pump for one spike, swap, or silence, or starts a machine fault. Requests come from another thread, so the pending flags use `Interlocked`. This is a second piece of shared state next to the dropped readings counter. |
| A second `Program.RunAsync` overload | `Program.cs` | Accepts simulators the caller built, an observer, and a channel capacity. The shutdown order itself did not change. |

## Tests

```bash
dotnet test tests/PumpTelemetry.Tests   # 312 tests: the app, the hooks, the broadcaster, the session, the metrics
cd ui && npm test                       # 179 tests: the screen state reducer, the status bar's summary, the explanation text, what the 3D view draws, and the trend charts
cd ui && npm run e2e                    # 10 browser tests against a running host (Playwright)
```

The browser tests use the dev server at `http://localhost:5173` unless `BASE_URL` names another page, such as the public demo. The first time, run `npx playwright install chromium`.

None of the C# tests waits in real time. The HTTP endpoints have no tests of their own: they are thin wrappers over `MonitorSession`, which does.
