export type ComponentKey =
  | 'plant'
  | 'pumps'
  | 'ticks'
  | 'channel'
  | 'consumer'
  | 'detector'
  | 'active'
  | 'alerts'
  | 'stats'
  | 'storage'
  | 'shutdown'
  | 'scorecard'
  | 'headroom'
  | 'trends'

export interface Explanation {
  title: string
  what: string
  why: string
  tryIt: string
  /** Path from the repository root to the file to read. */
  source: string
}

export const explanations: Record<ComponentKey, Explanation> = {
  plant: {
    title: 'Pump hall',
    what:
      'The four pumps drawn in three dimensions, each one moved by its own last reading. ' +
      'The impeller turns while the motor draws current. The particles in the pipes move at the speed of the flow. ' +
      'The bearing housing glows as its temperature rises, the skid shakes with vibration, and the needle on the gauge follows pressure. ' +
      'The beacon takes the color of the pump\'s most severe active alert and flashes until someone acknowledges it.',
    why:
      'A fault is easier to follow as a machine than as five numbers. ' +
      'Nothing here is animated for its own sake: what a reading means for the picture is worked out by one small pure function, which has tests, and the scene only draws the result. ' +
      'The scene is a view like any other on the page. It reads the same events and keeps no state of its own, so it cannot disagree with the panels below it.',
    tryIt:
      'Click a pump, then press Dry run on its card below. The particles thin out and stop, the skid starts to shake, the bearing begins to glow, and after 42 seconds the motor trips and the impeller coasts to a stop. ' +
      'Acknowledge its alerts and the beacon stops flashing.',
    source: 'ui/src/plant/visuals.ts',
  },
  pumps: {
    title: 'Device simulators',
    what:
      'Each pump is one task that builds a reading, writes it to the channel, then waits 100 to 500 ms. ' +
      'A reading holds discharge pressure, flow, vibration, bearing temperature, motor current, and a sequence number. ' +
      'The values come from a small model of a centrifugal pump: it runs where its own curve meets the curve of the piping, with a little sensor noise on top. ' +
      'A reading is stamped with the time the app received it, at the moment it is written.',
    why:
      'Each pump owns its own seeded random generator, because Random is not thread safe and a seed makes a run repeatable. ' +
      'The logic lives in NextReading and NextDelay, which never wait, so tests can call them directly.',
    tryIt:
      'Press Spike, Swap sequence, or Go silent on a pump, then follow that pump through the detector table to the alert feed. ' +
      'The second row starts a machine fault that unfolds over most of a minute and then clears: press Blocked discharge and watch pressure climb while flow and motor current fall. ' +
      'A real fault of that kind takes hours to weeks, and these are squeezed short so they can be watched. ' +
      'The cards show the last reading the consumer handled, so they lag when you slow the consumer. ' +
      'While the channel is dropping readings, the reading that carries your fault may be one of the dropped ones, and then nothing shows.',
    source: 'src/PumpTelemetry/Simulation/DeviceSimulator.cs',
  },
  ticks: {
    title: 'Silence watchdog',
    what:
      'A timer writes a tick message to the channel once a second. ' +
      'When the consumer handles a tick, it asks the detector which devices have been quiet for too long.',
    why:
      'A device that has stopped sending cannot report its own silence, so something else has to ask. ' +
      'Sending the question through the channel means the check runs on the consumer like every other message, and the detector needs no lock.',
    tryIt:
      'Press Go silent on a pump and watch its quiet time in the detector table. ' +
      'The alert appears on the first tick after the quiet time passes 5 seconds.',
    source: 'src/PumpTelemetry/Pipeline/SilenceWatchdog.cs',
  },
  channel: {
    title: 'Bounded channel',
    what:
      'One in-memory queue sits between everything that produces messages and the single consumer that reads them. ' +
      'Here it holds 50 messages so you can fill it. The console app uses 1,000.',
    why:
      'It is bounded so memory stays capped, and it uses DropOldest so a write never waits: when it is full, the oldest message is thrown away to make room. ' +
      'Producers are never stalled by a slow consumer, and the cost is that readings can be lost, so every drop is counted.',
    tryIt:
      'Move the consumer delay to 500 ms. The bar fills and the dropped count starts to climb, while the pumps keep writing at full speed. ' +
      'A full channel usually reads 49 of 50, because the count is taken just after the consumer removed a message.',
    source: 'src/PumpTelemetry/Pipeline/TelemetryPipeline.cs',
  },
  consumer: {
    title: 'Single consumer',
    what:
      'One loop reads the channel, one message at a time, in arrival order. ' +
      'It passes a reading or a tick to the detector and writes any alerts that come back.',
    why:
      'Because only this loop touches the detector, the detector needs no locks and each device’s readings are handled in order. ' +
      'A message that fails is counted and the loop carries on, so one bad message cannot stop the app.',
    tryIt:
      'Raise the delay and watch "waited" grow: that is how long each message sat in the channel. ' +
      'Waiting alone does not distort silence alerts, because quiet time is measured between the stamps on the messages. ' +
      'Dropping does: once the channel is full, readings and ticks are thrown away, a dropped reading looks like silence, and silence alerts can be late or false, even for a healthy pump. ' +
      'Pause, in the Shutdown order box, holds the consumer completely, so the channel fills and drops within seconds.',
    source: 'src/PumpTelemetry/Pipeline/TelemetryPipeline.cs',
  },
  detector: {
    title: 'Alert detector',
    what:
      'A plain synchronous class that keeps a little state per device: the highest sequence number seen, when the last reading was received, whether a silence alert is already out, ' +
      'which limits the pump is past, and a smoothed value and rate of change for pressure, vibration, and bearing temperature. ' +
      'This table is a copy of part of that state, taken by the consumer after each message.',
    why:
      'Pressure alerts on every reading above 100. Out of order alerts when a sequence number is at or below the highest seen, and the highest never moves backwards. ' +
      'Silence alerts once per outage, and the flag clears when the device sends again. ' +
      'Vibration, bearing temperature, and low flow are states, the way a plant alarm is: one alert when a level is entered, and no more until the value has come back through the limit by 10%. ' +
      'A trend warning is raised when a rising value is on course to pass its limit within 15 seconds.',
    tryIt:
      'Press Swap sequence and watch the highest sequence jump ahead and then hold while the late reading alerts. ' +
      'Press Go silent and watch the quiet time pass 5.0 s, the flag turn on, and then clear.',
    source: 'src/PumpTelemetry/Alerts/AlertDetector.cs',
  },
  active: {
    title: 'Active alerts',
    what:
      'The conditions that hold right now, one row per pump and condition. ' +
      'The alert list below says when something began. This says whether it is still going on, and whether anyone has acknowledged it.',
    why:
      'The detector reports its active states with every handled message, so this list needs no bookkeeping of its own and cannot drift from the detector. ' +
      'Acknowledging is something a person does, so the host remembers it and the detector knows nothing of it. ' +
      'An acknowledgement lasts as long as the condition does: when the condition clears it is forgotten, so the next occurrence starts unacknowledged.',
    tryIt:
      'Press Bearing wear on a pump. A vibration warning appears here after about 25 seconds, then turns critical, and a temperature row joins it. ' +
      'Acknowledge one and watch it stay acknowledged until the pump trips and restarts, when every row clears.',
    source: 'src/PumpTelemetry.Dashboard/AlertAcknowledgements.cs',
  },
  alerts: {
    title: 'Alert sink',
    what:
      'Each alert the detector returns is written to a sink, one at a time. ' +
      'In the console app the sink prints a line. Here the same alerts are also sent to this page.',
    why:
      'The sink is an interface so tests can collect alerts instead of printing them. ' +
      'Alerts are written one by one, so an alert that cannot be written does not take the others from the same message with it.',
    tryIt:
      'Trigger each fault and compare the alert text here with the lines in the terminal where the dashboard host is running. They are the same alerts. ' +
      'Press Blocked discharge and look for the trend warning: it arrives about ten seconds before the first high pressure alert.',
    source: 'src/PumpTelemetry/Alerts/ConsoleAlertSink.cs',
  },
  stats: {
    title: 'Pipeline totals',
    what:
      'Four running totals: readings processed, alerts raised, readings dropped, and messages that failed. ' +
      'The console app prints them when it stops.',
    why:
      'Three of them are only written by the consumer, so they are plain numbers. ' +
      'The dropped count is updated on whichever producer thread caused the drop, so it is the one counter that uses Interlocked.',
    tryIt:
      'Slow the consumer until readings drop, then stop the run. Processed plus dropped accounts for every reading the pumps wrote.',
    source: 'src/PumpTelemetry/Pipeline/PipelineStats.cs',
  },
  storage: {
    title: 'Postgres storage',
    what:
      'Every handled reading and every alert is handed to a storage writer, which saves them to Postgres in batches. ' +
      'Alerts that are drawn faded in the alert list were read back from the database: they were raised before this page connected.',
    why:
      'The writer has its own bounded queue and its own loop, so the consumer hands a row over and carries on at once. ' +
      'A slow or unreachable database costs stored history, counted here as rows not stored, but it never slows the consumer or holds back an alert. ' +
      'A reading is keyed on its device, time, and sequence number, so a batch that is retried is stored once.',
    tryIt:
      'Trigger a spike, then reload the page. The alert is still in the list, faded, because it came back from the database. ' +
      'Pause the consumer and the stored counts stop too: only readings the consumer has handled are stored.',
    source: 'src/PumpTelemetry.Dashboard/Storage/StorageWriter.cs',
  },
  shutdown: {
    title: 'Shutdown order',
    what:
      'Stopping happens in a fixed order: cancel the token, wait for every pump and the watchdog to stop, complete the channel writer, then let the consumer read what is left.',
    why:
      'Completing the writer before the producers have stopped would make a late write throw. ' +
      'The consumer takes no cancellation token on its read, so readings still in the channel are handled instead of thrown away.',
    tryIt:
      'Press Stop and watch the four steps light up in order. The totals that remain are the final ones. Press Start for a fresh run.',
    source: 'src/PumpTelemetry/Program.cs',
  },
  scorecard: {
    title: 'Alert scorecard',
    what:
      'A record of how well the alerting itself has worked since the host started. ' +
      'A trend warning says a value is on course to pass its limit. The first two figures say how often that came true and how much notice it gave. ' +
      'The others say how long an alert waited before someone acknowledged it, how many are waiting now, and how long a condition lasted before it cleared.',
    why:
      'An alert is only worth raising if it is right and someone acts on it. Counting alerts says neither. ' +
      'A warning that is followed by its limit alert is a hit, and the time between the two is the notice it gave. ' +
      'A warning that has seen no limit alert after 30 seconds is a miss. ' +
      'This is worked out in the host by watching what the detector reports, so the detector knows nothing of it.',
    tryIt:
      'Start Bearing wear on a pump below and watch its vibration chart. A trend warning is marked first, then the critical alert, and the notice appears here. ' +
      'Then acknowledge the alert on the Pipeline view and the time to acknowledge is counted.',
    source: 'src/PumpTelemetry.Dashboard/Metrics/AlertInsights.cs',
  },
  headroom: {
    title: 'Headroom',
    what:
      'For each pump, how far its last reading is from each critical limit, as a percentage of the limit. ' +
      '100% is far away, 0% is at the limit. Pressure, vibration, and bearing temperature must stay under theirs. Flow must stay over its own.',
    why:
      'Four pumps with four measurements each are sixteen numbers in four different units. ' +
      'Putting them all on one scale answers the question an operator actually has: which pump is closest to trouble, and on what?',
    tryIt:
      'Start Blocked discharge on a pump. Its pressure headroom shrinks as the pressure climbs, and that pump is called out as close before the alert is raised.',
    source: 'ui/src/operations/headroom.ts',
  },
  trends: {
    title: 'Trends',
    what:
      'Each measurement of each pump over time. The dashed lines are the limits the detector alerts on, and the marks along the top are the alerts it raised. ' +
      'Move the pointer over a chart to read a value and its time.',
    why:
      'Earlier readings come from Postgres, thinned to about 240 points a pump so the answer stays small whatever the time span. ' +
      'Each point keeps the worst value of its stretch of time and not the average, so a short spike is still there at the two hour span. ' +
      'Readings that arrive while the page is open are added from the live stream. A gap in a line is time when the pump sent nothing.',
    tryIt:
      'Start Bearing wear and watch vibration and bearing temperature climb through the warning line toward the critical one. ' +
      'Then start Dry run on another pump and watch its flow fall through its limit, which is the one limit drawn at the bottom.',
    source: 'src/PumpTelemetry.Dashboard/Storage/TelemetryStore.cs',
  },
}
