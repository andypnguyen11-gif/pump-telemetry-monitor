using System.Text.Json;
using PumpTelemetry.Simulation;

namespace PumpTelemetry.Dashboard;

/// <summary>
/// A local web host around the same pipeline the console app runs. It streams what the pipeline does to
/// the browser and accepts a few controls. Everything it does goes through MonitorSession and EventBroadcaster.
/// </summary>
public static class DashboardHost
{
    public static async Task<int> Main(string[] args)
    {
        var settings = HostSettings.From(Environment.GetEnvironmentVariable);

        // The runtime image has no curl, so the container's health check runs this same program as a probe.
        if (args is ["--healthcheck"])
        {
            return await ProbeAsync(settings) ? 0 : 1;
        }

        var app = Build(args, settings);

        Console.WriteLine($"Pump Telemetry dashboard host on {settings.Url}. Press Ctrl+C to stop.");
        await app.RunAsync();
        return 0;
    }

    /// <summary>True when a host that is already running at the configured address answers its health check.</summary>
    public static async Task<bool> ProbeAsync(HostSettings settings)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        try
        {
            var response = await client.GetAsync(settings.Url.Replace("0.0.0.0", "localhost") + "/healthz");
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    /// <summary>Builds the host and starts the pipeline's first run. The caller starts the web server.</summary>
    public static WebApplication Build(string[] args, HostSettings settings)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.WebHost.UseUrls(settings.Url);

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

        // In the container image the built page sits in wwwroot, so one address serves the page and the API.
        // In development there is no wwwroot and the Vite dev server serves the page instead.
        app.UseDefaultFiles();
        app.UseStaticFiles();
        MapEndpoints(app);

        var session = app.Services.GetRequiredService<MonitorSession>();
        session.Start();

        // Ctrl+C (or a container's stop signal) stops the web host, and the web host stopping runs the
        // pipeline's own shutdown order.
        app.Lifetime.ApplicationStopping.Register(() => session.StopAsync().GetAwaiter().GetResult());

        return app;
    }

    private static void MapEndpoints(WebApplication app)
    {
        // For a container platform's health check: the web server answers and says whether a run is active.
        app.MapGet("/healthz", (MonitorSession session) => new HealthDto("ok", session.GetState().Running));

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

    private sealed record HealthDto(string Status, bool Running);
}
