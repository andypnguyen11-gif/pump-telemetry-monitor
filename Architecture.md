# Architecture

Pump Telemetry Monitor has two layers.

- **The core** is a single console process with no client, server, network call, or database. The devices are tasks inside the app, and they talk to the processing code through one in-memory channel. Most of this document is about it.
- **The host** runs that same core behind a web server and connects it to the outside world: a browser page, Postgres, an MQTT broker, and a metrics backend. Every one of those is an adapter that plugs into a hook the core already had.

## System view

Thick arrows are data moving at runtime. Everything outside the "Core pipeline" box is optional: with no settings, the host simulates the pumps in process and stores nothing.

```mermaid
flowchart LR
    browser(["Browser<br/>React page, 3D pump hall"])

    subgraph devicesproc["PumpTelemetry.Devices: separate process"]
        publisher["MqttDevicePublisher x4<br/>same DeviceSimulator as the core"]
    end

    broker[["MQTT broker<br/>Mosquitto"]]

    subgraph host["PumpTelemetry.Dashboard: the host, one ASP.NET Core process"]
        direction TB
        session["MonitorSession<br/>owns one run, start and stop"]
        source{{"IReadingSource<br/>SimulatorSource or MqttSource"}}

        subgraph core["Core pipeline (src/PumpTelemetry), unchanged"]
            direction LR
            channel[["Channel<br/>bounded, DropOldest"]]
            consumer["TelemetryPipeline<br/>single consumer"]
            detector["AlertDetector"]
            channel ==> consumer ==> detector
        end

        observer{{"IPipelineObserver<br/>told about each handled message"}}
        broadcaster["EventBroadcaster<br/>SSE to browsers, pause and delay"]
        metrics["PipelineMetrics, PlantMetrics<br/>System.Diagnostics.Metrics"]
        insights["AlertInsights<br/>did a warning come true, time to acknowledge"]
        writer["StorageWriter<br/>own bounded queue, batches, retries"]
        guard["DemoGuard<br/>undoes pause and stop on a public page"]
        retention["RetentionJob<br/>deletes old rows hourly"]
    end

    postgres[("Postgres<br/>readings, alerts")]
    prometheus[("Prometheus<br/>OTLP receiver")]
    grafana["Grafana dashboard"]

    publisher ==>|"pumps/{id}/readings, JSON, at least once"| broker
    broker ==>|"subscribe"| source
    source -.->|"pumps/{id}/commands: fault requests"| broker
    broker -.-> publisher
    session -->|"creates per run"| source
    source ==>|"TelemetryProducer: TryWrite, stamped on arrival"| channel
    consumer ==> observer
    observer ==> metrics
    observer ==> insights
    insights -.->|"GET /api/insights"| browser
    insights ==>|"OTLP over HTTP"| prometheus
    observer ==> writer
    observer ==> broadcaster
    broadcaster ==>|"Server-Sent Events"| browser
    browser -->|"POST controls, rate limited in demo mode"| session
    guard -.->|"checks every second"| session
    writer ==>|"COPY to staging, insert ON CONFLICT DO NOTHING"| postgres
    retention -.-> postgres
    postgres -.->|"recent alerts, and history for the trend charts"| browser
    metrics ==>|"OTLP over HTTP"| prometheus
    prometheus --> grafana
```

What the diagram is meant to show:

- **The core has three hooks and the host uses all of them.** Readings come in through a `TelemetryProducer`, everything that watches goes through `IPipelineObserver`, and alerts leave through `IAlertSink`. The detector, the channel, and the consumer loop did not change when storage, MQTT, or metrics were added.
- **Nothing slow sits in the consumer's path.** The observers are called in order: the metrics and the alert scorecard, then storage, then the broadcaster. All but the last only record or enqueue. The broadcaster is last because it is the one that can hold the consumer, on purpose, when someone presses Pause or moves the delay slider.
- **Storage repeats the pipeline's own idea.** `StorageWriter` has a bounded queue that drops its oldest row when full, and a separate loop that writes batches. An unreachable database fills that queue and costs stored rows, which are counted. It cannot fill the pipeline's channel or delay an alert.
- **The alerting is measured from outside.** `AlertInsights` is one more observer. It matches each trend warning to the limit alert it predicted, times how long an alert waits for an operator, and times how long a condition lasts. The detector does not know it exists, so measuring the alerts cannot change them.
- **The trend charts read history the cheap way.** The page asks Postgres for the last while, thinned to about 240 points a pump with the worst value of each stretch kept, and then adds live readings from the event stream it already has.
- **MQTT is just another producer.** `MqttSource` writes with `TryWrite` and stamps each reading when it arrives, so backpressure, silence detection, and the shutdown order apply to it without special cases. A broker that goes down shows up as silent devices.

### Deployment

- **Locally:** `docker compose up --build` runs six containers: the app, the devices, Mosquitto, Postgres, Prometheus, and Grafana.
- **Public demo:** one app container and a Postgres service on Railway, with `DEMO_MODE=true` and the pumps simulated in process. `.railway/railway.ts` holds its settings.
- **One image, two targets:** the `Dockerfile` builds the page, publishes the host with the page in `wwwroot`, and has a second target, `devices`, for the pump process.

The rest of this document describes the core.

## Core components and connections

Thick arrows show data or control moving at runtime. Dotted arrows show configuration, implementation, and test relationships.

```mermaid
flowchart TB
    operator(["Operator at a terminal"])

    subgraph app["PumpTelemetry console app: one .NET 10 process, no server, no database"]
        direction TB
        program["Program.cs<br/>wires everything, owns the CancellationTokenSource,<br/>runs the shutdown order"]

        subgraph simulation["Simulation/"]
            profile["DeviceProfile<br/>tag, name, seed, design point, faults"]
            model["PumpModel<br/>pure functions: what the instruments read,<br/>healthy or partway through a machine fault"]
            sim["DeviceSimulator x4<br/>one Task per device, emits every 100 to 500 ms,<br/>NextReading() and NextDelay() have no waiting or I/O"]
        end

        subgraph pipeline["Pipeline/"]
            watchdog["SilenceWatchdog<br/>PeriodicTimer, 1 s tick"]
            channel[["Channel of TelemetryMessage<br/>bounded (default 1,000), DropOldest, single reader"]]
            consumer["TelemetryPipeline<br/>single consumer loop,<br/>a failing message is counted, not fatal,<br/>each alert is written on its own"]
            stats["PipelineStats<br/>readings processed, alerts raised, messages failed,<br/>readings dropped (Interlocked)"]
        end

        subgraph alerts["Alerts/"]
            options["AlertOptions<br/>pressure 100, silence 5 s, vibration, temperature<br/>and flow limits, trend horizon 15 s"]
            detector["AlertDetector<br/>synchronous, no locks, per-device state in a dictionary:<br/>sequence, silence, limit states, and trends,<br/>uses TimeProvider, alert text in the invariant culture"]
            isink{{"IAlertSink"}}
            consolesink["ConsoleAlertSink"]
        end

        subgraph models["Models/"]
            reading["TelemetryReading"]
            message["TelemetryMessage<br/>reading or tick, each with a monotonic timestamp"]
            alert["Alert"]
        end
    end

    terminal[/"Console output"/]

    subgraph tests["tests/PumpTelemetry.Tests: xUnit"]
        detectortests["AlertDetectorTests"]
        sinktests["ConsoleAlertSinkTests"]
        simtests["DeviceSimulatorTests"]
        pipelinetests["TelemetryPipelineTests<br/>ordering under load, drop accounting, drain"]
        collecting["CollectingAlertSink"]
        fakeclock["FakeTimeProvider"]
    end

    subgraph tooling["Development workflow"]
        ai["AI coding assistant<br/>guided by CLAUDE.md"]
        github["GitHub repository<br/>one pull request per task group"]
        sdk[".NET 10 SDK<br/>dotnet build, run, test"]
    end

    operator ==>|"dotnet run"| program
    operator ==>|"Ctrl+C"| program

    program ==>|"starts"| sim
    program ==>|"starts"| watchdog
    program ==>|"starts"| consumer
    program -.->|"cancel, then Complete the writer"| channel
    program -.->|"reads totals at exit"| stats

    profile -.->|"configures"| sim
    model -.->|"signals for the current moment"| sim
    sim ==>|"TelemetryReading, stamped on receipt"| channel
    watchdog ==>|"Tick, stamped when written"| channel
    channel ==>|"messages in arrival order"| consumer
    channel -.->|"dropped readings, counted on producer threads"| stats

    consumer ==>|"Process(reading, stamp) or CheckSilence(stamp)"| detector
    options -.->|"configures"| detector
    detector ==>|"Alert list"| consumer
    consumer ==>|"Write(alert)"| isink
    consumer -.->|"counts"| stats
    isink -.->|"implemented by"| consolesink
    consolesink ==>|"one line per alert"| terminal
    program ==>|"summary line"| terminal

    sim -.->|"creates"| reading
    channel -.->|"carries"| message
    detector -.->|"creates"| alert

    detectortests -.->|"tests"| detector
    sinktests -.->|"tests line format of"| consolesink
    fakeclock -.->|"controls time in"| detectortests
    simtests -.->|"tests"| sim
    pipelinetests -.->|"tests"| consumer
    collecting -.->|"implements"| isink
    pipelinetests -.->|"asserts on"| collecting

    ai -.->|"writes and edits code"| github
    github -.->|"source for"| sdk
    sdk -.->|"builds and runs"| app
    sdk -.->|"runs"| tests
```

## Runtime flow and shutdown

```mermaid
sequenceDiagram
    actor Operator
    participant Program
    participant Devices as DeviceSimulators
    participant Watchdog as SilenceWatchdog
    participant Channel
    participant Consumer as TelemetryPipeline
    participant Detector as AlertDetector
    participant Console

    Operator->>Program: dotnet run
    Program->>Consumer: start consumer loop
    Program->>Watchdog: start
    Program->>Devices: start one task per device

    loop every 100 to 500 ms per device
        Devices->>Channel: write TelemetryReading
        Channel->>Consumer: next message
        Consumer->>Detector: Process(reading, received timestamp)
        Detector->>Consumer: alerts, if any
        Consumer->>Console: print alert
    end

    loop every second
        Watchdog->>Channel: write Tick
        Channel->>Consumer: next message
        Consumer->>Detector: CheckSilence(tick timestamp)
        Detector->>Consumer: DeviceSilent alerts, if any
        Consumer->>Console: print alert
    end

    Operator->>Program: Ctrl+C
    Program->>Devices: cancel token
    Program->>Watchdog: cancel token
    Devices->>Program: tasks finished
    Watchdog->>Program: task finished
    Program->>Channel: Complete the writer
    Channel->>Consumer: remaining buffered messages
    Consumer->>Program: loop ends, channel drained
    Program->>Console: summary of readings, alerts, drops
```

## Technologies

- .NET 10 and C#, console app with a plain `Main`
- `System.Threading.Channels`, `Task`, `CancellationTokenSource`, `PeriodicTimer`, `TimeProvider` (all built in)
- xUnit and `Microsoft.Extensions.TimeProvider.Testing` (test project only)
- GitHub for source control, one pull request per task group in `Tasks.md`
- An AI coding assistant guided by the context file at the repository root

## Why it is shaped this way

- **One consumer.** All alert state lives on one logical thread, so the detector needs no locks and each device's readings are handled in arrival order.
- **Bounded channel with DropOldest.** Producers never wait on a slow consumer and memory is capped. The cost is that readings can be dropped under sustained overload, so drops are counted and printed at shutdown.
- **Ticks through the channel.** Silence checks run on the consumer like every other message, so no timer thread touches detector state.
- **Elapsed time for silence.** The quiet time comes from a monotonic timestamp, not from two times of day, so a correction to the system clock cannot fake a silence or hide a real one.
- **Stamped on the way in.** Readings and ticks carry the timestamp taken when they were written to the channel, and the silence check compares those two stamps. How long a message waited in the channel does not matter, so a consumer that falls behind cannot fake a silence or hide a real one.
- **One shared counter.** The drop callback runs on producer threads, so the dropped readings counter is the only state updated with `Interlocked`.
- **Plain `Main`.** The shutdown order is visible in one file: cancel, await producers and the watchdog, complete the writer, await the consumer. A producer or the consumer ending early starts the same shutdown, so a failure stops the app.
- **Scaling path.** To go beyond one consumer, partition by DeviceId into one channel and one detector per partition. Per-device order is preserved and the detector stays lock free.
