using System.Text.Json;
using PumpTelemetry.Simulation;

namespace PumpTelemetry.Dashboard;

/// <summary>
/// A local web host around the same pipeline the console app runs. It streams what the pipeline does to
/// the browser and accepts a few controls. Everything it does goes through MonitorSession and EventBroadcaster.
/// </summary>
public static class DashboardHost
{
    public const string Url = "http://localhost:5180";

    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.WebHost.UseUrls(Url);

        // The alert lines are the interesting console output here, so keep the web server's own logging quiet.
        builder.Logging.SetMinimumLevel(LogLevel.Warning);

        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<EventBroadcaster>();
        builder.Services.AddSingleton(services => new MonitorSession(
            services.GetRequiredService<EventBroadcaster>(),
            services.GetRequiredService<TimeProvider>()));
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            foreach (var converter in DashboardJson.Options.Converters)
            {
                options.SerializerOptions.Converters.Add(converter);
            }
        });

        var app = builder.Build();
        MapEndpoints(app);

        var session = app.Services.GetRequiredService<MonitorSession>();
        session.Start();

        // Ctrl+C stops the web host, and the web host stopping runs the pipeline's own shutdown order.
        app.Lifetime.ApplicationStopping.Register(() => session.StopAsync().GetAwaiter().GetResult());

        Console.WriteLine($"Pump Telemetry dashboard host on {Url}. Press Ctrl+C to stop.");
        app.Run();
    }

    private static void MapEndpoints(WebApplication app)
    {
        app.MapGet("/api/events", StreamEventsAsync);

        app.MapGet("/api/state", (MonitorSession session) => session.GetState());

        app.MapPost("/api/devices/{id}/faults/{kind}", (string id, string kind, MonitorSession session) =>
        {
            DeviceFault? fault = kind switch
            {
                "spike" => DeviceFault.PressureSpike,
                "swap" => DeviceFault.SequenceSwap,
                "silence" => DeviceFault.Silence,
                _ => null,
            };
            if (fault is null)
            {
                return Reason(StatusCodes.Status404NotFound, $"Unknown fault '{kind}'. Use spike, swap, or silence.");
            }

            return session.RequestFault(id, fault.Value) switch
            {
                FaultResult.Accepted => Results.Accepted(),
                FaultResult.UnknownDevice => Reason(StatusCodes.Status404NotFound, $"Unknown device '{id}'."),
                _ => Reason(StatusCodes.Status409Conflict, "The pipeline is not running."),
            };
        });

        app.MapPost("/api/consumer/delay", async (HttpContext context, MonitorSession session) =>
        {
            DelayRequest? request;
            try
            {
                request = await context.Request.ReadFromJsonAsync<DelayRequest>(context.RequestAborted);
            }
            catch (JsonException)
            {
                request = null;
            }

            return request?.Milliseconds is { } milliseconds && session.SetConsumerDelay(milliseconds)
                ? Results.NoContent()
                : Reason(
                    StatusCodes.Status400BadRequest,
                    $"Send {{ \"milliseconds\": n }} with n from 0 to {MonitorSession.MaxConsumerDelayMilliseconds}.");
        });

        app.MapPost("/api/consumer/pause", (MonitorSession session) =>
            session.SetConsumerPaused(true)
                ? Results.NoContent()
                : Reason(StatusCodes.Status409Conflict, "The pipeline is not running."));

        app.MapPost("/api/consumer/resume", (MonitorSession session) =>
            session.SetConsumerPaused(false)
                ? Results.NoContent()
                : Reason(StatusCodes.Status409Conflict, "The pipeline is not running."));

        app.MapPost("/api/run/stop", async (MonitorSession session) =>
            await session.StopAsync()
                ? Results.NoContent()
                : Reason(StatusCodes.Status409Conflict, "The pipeline is not running."));

        app.MapPost("/api/run/start", (MonitorSession session) =>
            session.Start()
                ? Results.NoContent()
                : Reason(StatusCodes.Status409Conflict, "The pipeline is already running."));
    }

    /// <summary>Server-Sent Events: one "data:" line of JSON per event, for as long as the browser stays connected.</summary>
    private static async Task StreamEventsAsync(
        HttpContext context,
        EventBroadcaster broadcaster,
        IHostApplicationLifetime lifetime)
    {
        context.Response.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache";

        // Ends the stream when the browser leaves, and also when the host is stopping. An open stream
        // would otherwise hold the host's shutdown up.
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(
            context.RequestAborted,
            lifetime.ApplicationStopping);
        using var subscription = broadcaster.Subscribe();

        try
        {
            await context.Response.Body.FlushAsync(ended.Token);
            await foreach (var json in subscription.Reader.ReadAllAsync(ended.Token))
            {
                await context.Response.WriteAsync($"data: {json}\n\n", ended.Token);
                await context.Response.Body.FlushAsync(ended.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // The browser disconnected or the host is stopping. Either way the stream is over.
        }
    }

    private static IResult Reason(int statusCode, string reason) => Results.Text(reason, statusCode: statusCode);

    private sealed record DelayRequest(int? Milliseconds);
}
