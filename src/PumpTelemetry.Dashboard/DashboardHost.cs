using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Npgsql;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using PumpTelemetry.Alerts;
using PumpTelemetry.Dashboard.Metrics;
using PumpTelemetry.Dashboard.Storage;
using PumpTelemetry.Models;
using PumpTelemetry.Mqtt;
using PumpTelemetry.Pipeline;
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
        var storage = AddStorage(builder.Services, settings);
        builder.Services.AddSingleton(services => new MonitorSession(
            services.GetRequiredService<EventBroadcaster>(),
            services.GetRequiredService<TimeProvider>(),
            observers: [.. Observers(storage, services)],
            createSource: settings.Mqtt is { } mqtt
                ? () => new MqttSource(mqtt, services.GetRequiredService<TimeProvider>())
                : null,
            demo: settings.DemoMode));
        AddDemoMode(builder.Services, settings);
        builder.Services.AddSingleton(services => new PipelineMetrics(services.GetRequiredService<TimeProvider>(), storage.Writer));
        builder.Services.AddSingleton(_ => new PlantMetrics(new AlertOptions()));
        builder.Services.AddSingleton<AlertInsights>();
        AddMetricsExport(builder.Services, settings);
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            foreach (var converter in DashboardJson.Options.Converters)
            {
                options.SerializerOptions.Converters.Add(converter);
            }
        });

        var app = builder.Build();

        if (settings.DemoMode)
        {
            // Behind a hosting platform's proxy every request seems to come from the proxy. This takes
            // the visitor's address from the header the proxy adds, so the limit is per visitor.
            app.UseForwardedHeaders();
            app.UseRateLimiter();
        }

        // In the container image the built page sits in wwwroot, so one address serves the page and the API.
        // In development there is no wwwroot and the Vite dev server serves the page instead.
        app.UseDefaultFiles();
        app.UseStaticFiles();
        MapEndpoints(app, settings);

        var session = app.Services.GetRequiredService<MonitorSession>();
        session.Start();

        // Ctrl+C (or a container's stop signal) stops the web host, and the web host stopping runs the
        // pipeline's own shutdown order.
        app.Lifetime.ApplicationStopping.Register(() => session.StopAsync().GetAwaiter().GetResult());

        return app;
    }

    /// <summary>How many control requests one address may make in each ten seconds, in demo mode.</summary>
    public const int ControlRequestsPerWindow = 30;

    private const string ControlPolicy = "controls";

    private static void AddDemoMode(IServiceCollection services, HostSettings settings)
    {
        if (!settings.DemoMode)
        {
            return;
        }

        services.AddSingleton<DemoGuard>();
        services.AddHostedService<DemoGuardService>();

        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor;

            // The proxy's own address is not known ahead of time on a hosting platform, so any is accepted.
            // That is safe here because the address is only used to share out a rate limit.
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
        });

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(ControlPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = ControlRequestsPerWindow,
                    Window = TimeSpan.FromSeconds(10),
                }));
        });
    }

    private static IEnumerable<IPipelineObserver> Observers(StorageFeature storage, IServiceProvider services)
    {
        yield return services.GetRequiredService<PipelineMetrics>();
        yield return services.GetRequiredService<PlantMetrics>();
        yield return services.GetRequiredService<AlertInsights>();
        if (storage.Writer is not null)
        {
            yield return storage.Writer;
        }
    }

    // The metrics are always recorded, which costs next to nothing. They are only sent somewhere when
    // the host is told where, as OTLP over HTTP. Prometheus accepts that directly.
    private static void AddMetricsExport(IServiceCollection services, HostSettings settings)
    {
        if (settings.MetricsEndpoint is null)
        {
            return;
        }

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService("pump-telemetry"))
            .WithMetrics(metrics => metrics
                .AddMeter(PipelineMetrics.MeterName)
                .AddOtlpExporter((exporter, reader) =>
                {
                    exporter.Endpoint = settings.MetricsEndpoint;
                    exporter.Protocol = OtlpExportProtocol.HttpProtobuf;
                    reader.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = 5_000;
                }));
    }

    // With no database configured the host runs exactly as before and stores nothing.
    private static StorageFeature AddStorage(IServiceCollection services, HostSettings settings)
    {
        if (settings.DatabaseUrl is null)
        {
            var disabled = new StorageFeature(null, null);
            services.AddSingleton(disabled);
            return disabled;
        }

        var dataSource = NpgsqlDataSource.Create(PostgresConnection.ToConnectionString(settings.DatabaseUrl));
        var store = new TelemetryStore(dataSource);
        var feature = new StorageFeature(store, new StorageWriter(store.WriteAsync, TimeProvider.System));

        services.AddSingleton(dataSource);
        services.AddSingleton(feature);
        services.AddHostedService(_ => new StorageService(feature.Writer!));
        services.AddHostedService(_ => new RetentionJob(store, settings.Retention, TimeProvider.System));
        return feature;
    }

    private static void MapEndpoints(WebApplication app, HostSettings settings)
    {
        // For a container platform's health check: the web server answers and says whether a run is active.
        app.MapGet("/healthz", (MonitorSession session) => new HealthDto("ok", session.GetState().Running));

        app.MapGet("/api/events", StreamEventsAsync);

        app.MapGet("/api/state", (MonitorSession session) => session.GetState());

        app.MapGet("/api/storage", (StorageFeature storage) => StorageDto.From(storage.Writer?.Stats));

        // Alerts from before this page was opened, and from before the host last restarted.
        app.MapGet("/api/alerts/recent", async (int? limit, StorageFeature storage, CancellationToken cancellationToken) =>
        {
            if (storage.Store is null)
            {
                return Results.Json(Array.Empty<AlertDto>(), DashboardJson.Options);
            }

            try
            {
                var alerts = await storage.Store.RecentAlertsAsync(Math.Clamp(limit ?? 50, 1, 200), cancellationToken);
                return Results.Json(
                    alerts.Select(AlertDto.From),
                    DashboardJson.Options);
            }
            catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
            {
                return Reason(StatusCodes.Status503ServiceUnavailable, "The database is not reachable.");
            }
        });

        // How well the alerting has done since the host started. Kept in memory, so it needs no database.
        app.MapGet("/api/insights", (AlertInsights insights) => insights.Snapshot());

        // What the trend charts start from: the stored readings of the last while, thinned to a few
        // hundred points a pump, and the alerts raised in that time.
        app.MapGet("/api/history", async (int? minutes, StorageFeature storage, TimeProvider timeProvider, CancellationToken cancellationToken) =>
        {
            var span = TimeSpan.FromMinutes(Math.Clamp(minutes ?? 5, 1, HistoryDto.MaxMinutes));
            var bucket = HistoryDto.BucketFor(span);
            if (storage.Store is null)
            {
                return Results.Json(HistoryDto.Empty(bucket), DashboardJson.Options);
            }

            try
            {
                var since = timeProvider.GetUtcNow() - span;
                var points = await storage.Store.HistoryAsync(since, bucket, cancellationToken);
                var alerts = await storage.Store.AlertsSinceAsync(since, HistoryDto.MaxAlerts, cancellationToken);
                return Results.Json(HistoryDto.From(bucket, points, alerts), DashboardJson.Options);
            }
            catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
            {
                return Reason(StatusCodes.Status503ServiceUnavailable, "The database is not reachable.");
            }
        });

        // Everything that changes the run goes through this group, so demo mode can limit it in one place.
        var controls = app.MapGroup("/api");
        if (settings.DemoMode)
        {
            controls.RequireRateLimiting(ControlPolicy);
        }

        controls.MapPost("/devices/{id}/faults/{kind}", async (string id, string kind, MonitorSession session) =>
        {
            // The same names a device listens for on its commands topic.
            var fault = MqttContract.ParseCommand(kind);
            if (fault is null)
            {
                return Reason(
                    StatusCodes.Status404NotFound,
                    $"Unknown fault '{kind}'. Use spike, swap, silence, bearing-wear, cavitation, blocked-discharge, or dry-run.");
            }

            return await session.RequestFaultAsync(id, fault.Value) switch
            {
                FaultResult.Accepted => Results.Accepted(),
                FaultResult.UnknownDevice => Reason(StatusCodes.Status404NotFound, $"Unknown device '{id}'."),
                FaultResult.Unavailable => Reason(StatusCodes.Status503ServiceUnavailable, "The devices cannot be reached right now."),
                _ => Reason(StatusCodes.Status409Conflict, "The pipeline is not running."),
            };
        });

        controls.MapPost("/alerts/{deviceId}/{type}/ack", (string deviceId, string type, MonitorSession session, AlertInsights insights) =>
        {
            // A number parses as an enum too, so only a name is accepted.
            if (!Enum.TryParse<AlertType>(type, ignoreCase: true, out var alertType) || !Enum.IsDefined(alertType) || int.TryParse(type, out _))
            {
                return Reason(StatusCodes.Status404NotFound, $"Unknown alert type '{type}'.");
            }

            if (!session.AcknowledgeAlert(deviceId, alertType))
            {
                return Reason(StatusCodes.Status409Conflict, "That alert is not active.");
            }

            insights.Acknowledged(deviceId, alertType);
            return Results.NoContent();
        });

        controls.MapPost("/consumer/delay", async (HttpContext context, MonitorSession session) =>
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

        controls.MapPost("/consumer/pause", (MonitorSession session) =>
            session.SetConsumerPaused(true)
                ? Results.NoContent()
                : Reason(StatusCodes.Status409Conflict, "The pipeline is not running."));

        controls.MapPost("/consumer/resume", (MonitorSession session) =>
            session.SetConsumerPaused(false)
                ? Results.NoContent()
                : Reason(StatusCodes.Status409Conflict, "The pipeline is not running."));

        controls.MapPost("/run/stop", async (MonitorSession session) =>
            await session.StopAsync()
                ? Results.NoContent()
                : Reason(StatusCodes.Status409Conflict, "The pipeline is not running."));

        controls.MapPost("/run/start", (MonitorSession session) =>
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
