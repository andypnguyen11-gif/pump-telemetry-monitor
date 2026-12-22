# Performance

Measured numbers for the pipeline, and how to get your own.

## How it is measured

`src/PumpTelemetry.LoadTest` drives the real channel, consumer, and detector with synthetic readings. The producers are the only part that differs from the app: a simulated pump sends about three readings a second, and these send as many as they are told to.

```bash
dotnet run -c Release --project src/PumpTelemetry.LoadTest

# also measure with Postgres storage attached
docker run -d --name loadtest-pg -e POSTGRES_USER=pump -e POSTGRES_PASSWORD=pump -e POSTGRES_DB=telemetry -p 55432:5432 postgres:17-alpine
DATABASE_URL=postgresql://pump:pump@localhost:55432/telemetry dotnet run -c Release --project src/PumpTelemetry.LoadTest
```

Each scenario runs for 10 seconds after a short warm up, with the default channel capacity of 1,000.

- **Offered** is what the producers wrote. **Handled** is what the consumer processed.
- **Dropped** is the share of readings the full channel discarded (`DropOldest`).
- **Wait** is the time from a reading being written to the consumer handling it, for readings that were handled.

## Results

One run on an Apple M5 Pro (18 cores, 64 GB), .NET 10, Release build. Producers, consumer, and Postgres (in Docker) all shared the one machine.

| Scenario | Devices | Offered/s | Handled/s | Dropped | p50 wait | p99 wait | Max wait | Rows stored | Rows not stored |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 1,000 readings/s | 100 | 1,000 | 1,000 | 0.00% | 0.3 ms | 1.4 ms | 1.5 ms | n/a | n/a |
| 10,000 readings/s | 100 | 9,989 | 9,989 | 0.00% | 0.2 ms | 1.4 ms | 2.5 ms | n/a | n/a |
| 100,000 readings/s | 100 | 99,975 | 99,975 | 0.00% | 0.3 ms | 1.4 ms | 3.3 ms | n/a | n/a |
| 500,000 readings/s | 100 | 499,912 | 499,316 | 0.12% | 0.5 ms | 1.1 ms | 3.6 ms | n/a | n/a |
| 1,000,000 readings/s | 100 | 999,747 | 652,182 | 34.77% | 0.8 ms | 1.3 ms | 2.0 ms | n/a | n/a |
| flat out | 8 | 4,767,500 | 203,260 | 95.74% | 0.3 ms | 0.5 ms | 26.2 ms | n/a | n/a |
| 1,000 readings/s, stored | 100 | 990 | 990 | 0.00% | 0.2 ms | 1.9 ms | 2.0 ms | 9,906 | 0 |
| 10,000 readings/s, stored | 100 | 9,989 | 9,989 | 0.00% | 0.2 ms | 2.1 ms | 5.5 ms | 99,900 | 0 |
| 50,000 readings/s, stored | 100 | 49,992 | 49,992 | 0.00% | 0.2 ms | 1.7 ms | 5.4 ms | 500,000 | 0 |
| 100,000 readings/s, stored | 100 | 99,979 | 99,979 | 0.00% | 0.2 ms | 2.0 ms | 6.3 ms | 970,000 | 29,900 |

## What the numbers say

- **The single consumer handles about 500,000 readings a second with almost nothing dropped**, and about 650,000 a second at its limit. One consumer was chosen for correctness (it owns all the alert state, so there are no locks). These numbers show the choice costs nothing at any realistic load: the four simulated pumps produce about 13 readings a second.
- **Waiting stays between one and two milliseconds at the 99th percentile, even under overload.** That is `DropOldest` doing its job. The channel holds at most 1,000 messages, so a reading is handled quickly or not at all. Latency is bounded and the cost of overload is paid in dropped readings, which are counted.
- **Overload does not slow the producers.** In the flat out run the producers wrote nearly five million readings a second. None of them waited for the consumer. That run also shows the consumer handling fewer readings than in the paced runs, because eight producers spinning without pause compete with it for the same cores.
- **Postgres storage keeps up to about 50,000 rows a second with nothing lost**, and stored 97% at 100,000 a second. Attaching storage did not change the pipeline's own numbers: handled per second and wait times are the same with and without it, because the writer has its own queue and never makes the consumer wait.

## A bottleneck this found

The first run of this test stored only about 2,000 rows a second, however fast readings arrived. The storage writer paused for half a second before every batch so that a quiet system would still write in batches, and it paused even when a full batch was already waiting. With batches of 500 that capped it at about 1,000 to 2,000 rows a second, and at 10,000 readings a second it lost 80% of them.

The fix was to skip the pause when a full batch is waiting, and to raise the batch size to 5,000. `StorageWriterTests.A_full_batch_is_written_at_once_without_lingering` pins it. At the app's real load of 13 readings a second this would never have shown up, which is the case for measuring.

## Limits of these numbers

- One machine, one run, with the load generator on the same cores as the thing being measured. Treat them as the right order of magnitude, not as exact figures.
- These numbers were taken again after the detector gained limit alerts and trend warnings, which add a few arithmetic operations per reading and allocate nothing. The consumer's limit moved from about 700,000 readings a second to about 650,000.
- The synthetic readings are steady and never alert. A run with many alerts would be slower, because each alert is written to a sink.
- Readings over MQTT are not measured here. That path adds a broker and JSON parsing, and would be limited by those long before the pipeline.
