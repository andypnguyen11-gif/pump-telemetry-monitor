# Realistic plant design

Date: 2026-12-22

## Purpose

Today a pump is a random pressure and a fault is a button. This change makes each pump behave like a machine, makes its failures unfold over time, gives the alerts what a plant alarm system has, and shows the plant in 3D.

Success means a visitor can open the page, start a bearing failure on one pump, and watch vibration climb, then temperature, then the trip, with a trend warning raised before either hard limit is reached.

It is built as three pull requests, each of which works without the next.

## What stays the same

- Every architecture rule in `CLAUDE.md`: one consumer owns all alert state, producers never wait, silence goes through the channel, time comes from `TimeProvider`.
- `PressureHigh`, `OutOfOrder`, and `DeviceSilent` behave exactly as before, including "every reading above the threshold alerts".
- The core gains no package, no I/O, and no settings file.

## Part 1: the pump model, scenarios, and names

### Names

The four devices take plant tags, and each profile gains a display name:

| Tag | Name |
|---|---|
| `P-101A` | Raw water intake A |
| `P-101B` | Raw water intake B |
| `P-201` | Filter feed |
| `P-301` | High service |

The tag is the device id everywhere (alerts, MQTT topics, storage). The name is shown on the page next to it.

### Reading

`TelemetryReading` gains three measurements. `Temperature` now means bearing temperature.

| Field | Unit | Healthy |
|---|---|---|
| `Pressure` (discharge) | psi | the pump's design pressure, about 75 |
| `Temperature` (bearing) | °C | 45 |
| `Flow` | gpm | the pump's design flow, about 400 |
| `Vibration` | mm/s RMS | 1.0 |
| `MotorCurrent` | A | the motor's full load current, about 42 |

### Model

`Simulation/PumpModel` is a static class of pure functions. Given a pump's design values (`PumpSpec`), a scenario, and how long the scenario has been running, it returns the five signals with no noise, so tests have one exact answer.

It works in fractions of the design point. With `q` as flow and `h` as pressure, both 1.0 at the design point:

- Pump curve: `h = s - (s - 1) q²`, with shutoff head `s = 1.45`.
- System curve: `h = h0 + (1 - h0) q² / v²`, with static head `h0 = 0.4` and discharge valve opening `v` (1 is open).
- The pump runs where the two meet. Closing the valve walks the pump up its curve toward shutoff: pressure rises and flow falls.
- Losing suction scales the pump curve down by `(1 - d)`.
- Motor current is `0.45 + 0.55 q` of full load, so a pump moving no water draws less, which is how a real underload relay sees dry running.

`DeviceSimulator` adds small seeded noise to each signal. The old `MinPressure`, `MaxPressure`, `MinTemperature`, and `MaxTemperature` profile settings go away, because the model replaces them. A uniform random pressure between 60 and 90 had no trend to detect.

### Scenarios

Four machine faults join `DeviceFault`. Each is requested the same way a spike is, runs for a fixed time, and ends with the pump healthy again. A new request replaces a running scenario. Real failures take hours to weeks; these are compressed to under a minute and the documents say so.

| Scenario | What happens | Ends |
|---|---|---|
| `BearingWear` | Vibration grows exponentially from 1 to 9 mm/s over 55 s. Bearing temperature follows later, reaching 100 °C. Current creeps up. | Trips on temperature at 55 s, restarts at 70 s |
| `Cavitation` | Suction is restricted over 15 s, held, then restored. Pressure and flow sag and turn erratic. Vibration reaches 6 mm/s. | Recovers at 45 s |
| `BlockedDischarge` | The discharge valve closes over 25 s. Pressure climbs past the 100 psi threshold toward shutoff, flow collapses, current falls. | Trips on pressure at 22 s, restarts at 35 s |
| `DryRun` | Suction is lost in 4 s. Pressure and flow fall to nothing, current drops to an underload, bearing temperature climbs steadily. | Trips on temperature at 42 s, restarts at 47 s |

Scenario progress is measured with `TimeProvider.GetTimestamp()` from the reading at which it started. The request arrives from another thread, so it is handed over with `Interlocked`, the same way the three existing faults are.

### What else changes

- MQTT: the reading payload carries the new fields and is rejected when any is not finite. Four new command names.
- Storage: `readings` gains `flow`, `vibration`, and `motor_current`, added with `ADD COLUMN IF NOT EXISTS` so an existing database upgrades in place.
- Host: the reading sent to the browser has the new fields, devices are sent as tag and name, and the fault endpoint accepts the four scenarios.
- Page: each pump card shows its name and all five signals, and has a scenario picker.

## Part 2: alerts

### Severity

`Alert` gains `Severity`: `Warning` or `Critical`. `PressureHigh` and `DeviceSilent` are critical and `OutOfOrder` is a warning.

### Limit alerts

Three new alert types watch the new signals. Unlike `PressureHigh` they are states, the way a plant alarm is: one alert when the value enters a level, nothing while it stays, and a clear when it comes back through the limit by a margin of 10%. The margin stops a value that hovers at a limit from alerting over and over.

| Type | Warning | Critical |
|---|---|---|
| `VibrationHigh` | above 2.8 mm/s | above 7.1 mm/s |
| `TemperatureHigh` | above 80 °C | above 95 °C |
| `FlowLow` | none | below 150 gpm |

The vibration limits are the zone boundaries commonly cited from ISO 10816-1 for medium machines. The temperature limits are typical plant practice and not from a standard.

A reading that arrived out of order is older than what the detector already knows, so it does not move these states or the trends below.

### Trend warning

`TrendWarning` fires when a signal is rising fast enough to pass its limit soon: pressure toward its threshold, vibration and temperature toward their critical limits.

For each signal the detector keeps a smoothed value and a smoothed rate of change, both exponential averages with a 2 second time constant, updated from the receive stamps on the messages. When the value is below the limit, the rate is positive, and `(limit - value) / rate` is 15 seconds or less, it raises one warning that says the rate and the projected time. It is armed again once the rate is no longer positive.

A reading at or above the limit is not fed to the trend, because the limit alert already covers it. That also keeps a single pressure spike from looking like a steep rise.

This costs a few arithmetic operations per reading and allocates nothing, so the measured throughput stands.

### Active alerts and acknowledge

The detector reports which states are active right now (`ActiveAlert`: device, type, severity), next to the device snapshot it already gives the observer.

Acknowledging is something an operator does, so it lives in the host. `AlertAcknowledgements` remembers which active alerts have been acknowledged and forgets one when its state clears, so the next occurrence starts unacknowledged. `POST /api/alerts/{deviceId}/{type}/ack` records one.

The page gets an Active alerts panel: one row per active state with its severity and an Acknowledge button. The alert feed shows severity on every line.

Storage: `alerts` gains `severity`.

## Part 3: the plant in 3D

A Three.js scene at the top of the page shows the pump hall. Everything it draws comes from the same events the rest of the page uses, never from the name of a scenario.

| What you see | What drives it |
|---|---|
| Impeller spinning behind a glass casing | Motor current: stopped at 0 A |
| Particles moving through the suction and discharge pipes | Flow |
| Bearing housing glowing from dull to orange to red | Bearing temperature |
| The pump skid shaking | Vibration above its healthy level |
| A beacon on each pump: amber or red, flashing until acknowledged | The pump's most severe active alert |
| A discharge gauge needle | Pressure |

Clicking a pump selects it: the camera moves to it and a panel shows its five signals and the scenario buttons. The camera orbits slowly until the visitor drags it.

Structure, under `ui/src/plant/`:

- `visuals.ts`: pure functions from a pump's state to what to draw (speed, glow, shake, beacon). All the logic is here and all of it is unit tested.
- `PlantScene.ts`: builds the Three.js objects and applies those values each frame. No decisions of its own.
- `PlantView.tsx`: the React wrapper. Loads the scene as its own chunk so the page appears before Three.js arrives, handles resize, and disposes everything on unmount.

`three` is the one new dependency. It is used directly, without a React binding, because the scene is one imperative object and a binding would add a second dependency to do the same job.

With `prefers-reduced-motion` the orbit and the shake are off. Without WebGL the section shows a short note and the rest of the page works.

## Testing

- Model: each scenario at fixed times, exact values.
- Simulator: a seeded healthy pump stays inside the normal ranges; a requested scenario starts on the next reading and ends on time; the same seed repeats.
- Detector: each limit at its boundary, the clear margin, escalation, one alert per excursion, the trend's projection, and an out of order reading leaving the states alone. One test runs each scenario through a seeded simulator and the detector and checks the exact sequence of alerts; another runs 5,000 healthy readings and expects none.
- Host: acknowledge, its forgetting, the new endpoints, the new event fields.
- Integration: the new columns round trip, and an older table upgrades in place.
- Page: reducer tests for the new state, and `visuals.ts`.

The scenario tests use a fake clock as a source of timestamps and call `NextReading()` directly, as the `DemoGuard` tests do.

## Out of scope

Replaying a stored scenario, alert shelving, per device thresholds, and login on the controls.
