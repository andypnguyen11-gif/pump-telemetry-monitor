# Architecture

Pump Telemetry Monitor is a single console process. There is no client, server, network call, or database: the "devices" are tasks inside the app, and they talk to the processing code through one in-memory channel.

## Components and connections

Thick arrows show data or control moving at runtime. Dotted arrows show configuration, implementation, and test relationships.

```mermaid
flowchart TB
    operator(["Operator at a terminal"])

    subgraph app["PumpTelemetry console app: one .NET 10 process, no server, no database"]
        direction TB
        program["Program.cs<br/>wires everything, owns the CancellationTokenSource,<br/>runs the shutdown order"]

        subgraph simulation["Simulation/"]
            profile["DeviceProfile<br/>seed, ranges, faults"]
            sim["DeviceSimulator x4<br/>one Task per device, emits every 100 to 500 ms,<br/>NextReading() and NextDelay() have no waiting or I/O"]
        end

        subgraph pipeline["Pipeline/"]
            watchdog["SilenceWatchdog<br/>PeriodicTimer, 1 s tick"]
            channel[["Channel of TelemetryMessage<br/>bounded (default 1,000), DropOldest, single reader"]]
            consumer["TelemetryPipeline<br/>single consumer loop,<br/>a failing message is counted, not fatal,<br/>each alert is written on its own"]
            stats["PipelineStats<br/>readings processed, alerts raised, messages failed,<br/>readings dropped (Interlocked)"]
        end

        subgraph alerts["Alerts/"]
            options["AlertOptions<br/>threshold 100, silence 5 s"]
            detector["AlertDetector<br/>synchronous, no locks, per-device state in a dictionary,<br/>uses TimeProvider, alert text in the invariant culture"]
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
