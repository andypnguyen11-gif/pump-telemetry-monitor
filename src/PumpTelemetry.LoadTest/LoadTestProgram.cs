using System.Globalization;
using Npgsql;
using PumpTelemetry.Dashboard.Storage;
using PumpTelemetry.Pipeline;

namespace PumpTelemetry.LoadTest;

/// <summary>
/// Runs a fixed set of load scenarios and prints the results as a Markdown table.
/// Run it in Release: dotnet run -c Release --project src/PumpTelemetry.LoadTest
/// Set DATABASE_URL to also measure the pipeline with Postgres storage attached.
/// </summary>
public static class LoadTestProgram
{
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(10);

    public static async Task Main()
    {
        const int Capacity = TelemetryPipeline.DefaultCapacity;
        var results = new List<LoadResult>();

        // A short unmeasured run first, so the measured ones do not include the cost of compiling the code.
        await LoadScenario.RunAsync("warm up", 4, 10_000, TimeSpan.FromSeconds(2), Capacity);

        foreach (var rate in (double[])[1_000, 10_000, 100_000, 500_000, 1_000_000])
        {
            results.Add(await LoadScenario.RunAsync($"{rate:N0} readings/s", 100, rate, Duration, Capacity));
        }

        results.Add(await LoadScenario.RunAsync("flat out", 8, null, Duration, Capacity));

        if (Environment.GetEnvironmentVariable("DATABASE_URL") is { Length: > 0 } databaseUrl)
        {
            await using var dataSource = NpgsqlDataSource.Create(PostgresConnection.ToConnectionString(databaseUrl));
            var store = new TelemetryStore(dataSource);
            foreach (var rate in (double[])[1_000, 10_000, 50_000, 100_000])
            {
                results.Add(await LoadScenario.RunAsync($"{rate:N0} readings/s, stored", 100, rate, Duration, Capacity, store));
            }
        }

        Print(results);
    }

    private static void Print(IReadOnlyList<LoadResult> results)
    {
        var culture = CultureInfo.InvariantCulture;
        Console.WriteLine("| Scenario | Devices | Offered/s | Handled/s | Dropped | p50 wait | p99 wait | Max wait | Rows stored | Rows not stored |");
        Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var r in results)
        {
            var stored = r.Storage is null ? "n/a" : (r.Storage.ReadingsWritten + r.Storage.AlertsWritten).ToString("N0", culture);
            var notStored = r.Storage is null ? "n/a" : r.Storage.RowsDropped.ToString("N0", culture);
            Console.WriteLine(string.Create(
                culture,
                $"| {r.Name} | {r.Devices} | {r.OfferedPerSecond:N0} | {r.HandledPerSecond:N0} | {r.DroppedPercent:N2}% | {r.P50Milliseconds:N1} ms | {r.P99Milliseconds:N1} ms | {r.MaxMilliseconds:N1} ms | {stored} | {notStored} |"));
        }
    }
}
