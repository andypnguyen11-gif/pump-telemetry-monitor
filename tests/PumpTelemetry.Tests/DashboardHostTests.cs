using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using PumpTelemetry.Dashboard;

namespace PumpTelemetry.Tests;

public class DashboardHostTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>Starts the real host on a free local port and returns it with a client pointed at it.</summary>
    internal static async Task<(WebApplication App, HttpClient Client)> StartAsync(HostSettings? settings = null)
    {
        var app = DashboardHost.Build([], (settings ?? new HostSettings()) with { Url = "http://127.0.0.1:0" });
        await app.StartAsync().WaitAsync(Timeout);

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return (app, new HttpClient { BaseAddress = new Uri(address), Timeout = Timeout });
    }

    [Fact]
    public async Task The_health_check_answers_and_reports_the_run()
    {
        var (app, client) = await StartAsync();
        await using (app)
        using (client)
        {
            var response = await client.GetAsync("/healthz");
            var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("ok", body.GetProperty("status").GetString());
            Assert.True(body.GetProperty("running").GetBoolean());
        }
    }

    [Fact]
    public async Task The_probe_passes_while_the_host_runs_and_fails_once_it_has_stopped()
    {
        var (app, client) = await StartAsync();
        var settings = new HostSettings { Url = client.BaseAddress!.ToString().TrimEnd('/') };
        using (client)
        {
            var whileRunning = await DashboardHost.ProbeAsync(settings);
            await app.StopAsync().WaitAsync(Timeout);
            await app.DisposeAsync();
            var afterStop = await DashboardHost.ProbeAsync(settings);

            Assert.True(whileRunning);
            Assert.False(afterStop);
        }
    }

    [Fact]
    public async Task With_no_database_storage_reports_itself_off_and_there_is_no_alert_history()
    {
        var (app, client) = await StartAsync();
        await using (app)
        using (client)
        {
            var storage = JsonDocument.Parse(await client.GetStringAsync("/api/storage")).RootElement;
            var history = await client.GetStringAsync("/api/alerts/recent");

            Assert.False(storage.GetProperty("enabled").GetBoolean());
            Assert.Equal("[]", history);
        }
    }

    [Fact]
    public async Task In_demo_mode_one_address_is_limited_in_how_fast_it_can_press_the_controls()
    {
        var (app, client) = await StartAsync(new HostSettings { DemoMode = true });
        await using (app)
        using (client)
        {
            var statuses = new List<HttpStatusCode>();
            for (var request = 0; request <= DashboardHost.ControlRequestsPerWindow; request++)
            {
                statuses.Add((await client.PostAsync("/api/consumer/resume", null)).StatusCode);
            }

            var state = JsonDocument.Parse(await client.GetStringAsync("/api/state")).RootElement;

            // Resuming a consumer that is not paused changes nothing, so every allowed request answers the same.
            Assert.All(statuses.Take(DashboardHost.ControlRequestsPerWindow), status => Assert.Equal(HttpStatusCode.NoContent, status));
            Assert.Equal(HttpStatusCode.TooManyRequests, statuses.Last());
            Assert.True(state.GetProperty("demo").GetBoolean());
        }
    }

    [Fact]
    public async Task Outside_demo_mode_the_controls_are_not_limited()
    {
        var (app, client) = await StartAsync();
        await using (app)
        using (client)
        {
            var statuses = new List<HttpStatusCode>();
            for (var request = 0; request <= DashboardHost.ControlRequestsPerWindow; request++)
            {
                statuses.Add((await client.PostAsync("/api/consumer/resume", null)).StatusCode);
            }

            Assert.All(statuses, status => Assert.Equal(HttpStatusCode.NoContent, status));
        }
    }

    [Theory]
    [InlineData("spike")]
    [InlineData("swap")]
    [InlineData("silence")]
    [InlineData("bearing-wear")]
    [InlineData("cavitation")]
    [InlineData("blocked-discharge")]
    [InlineData("dry-run")]
    public async Task Each_fault_can_be_requested_by_name(string kind)
    {
        var (app, client) = await StartAsync();
        await using (app)
        using (client)
        {
            var response = await client.PostAsync($"/api/devices/P-101A/faults/{kind}", null);

            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        }
    }

    [Fact]
    public async Task An_unknown_fault_is_refused_with_the_names_that_work()
    {
        var (app, client) = await StartAsync();
        await using (app)
        using (client)
        {
            var response = await client.PostAsync("/api/devices/P-101A/faults/explode", null);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(
                "Unknown fault 'explode'. Use spike, swap, silence, bearing-wear, cavitation, blocked-discharge, or dry-run.",
                await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task The_state_lists_each_device_with_its_tag_and_name()
    {
        var (app, client) = await StartAsync();
        await using (app)
        using (client)
        {
            var state = JsonDocument.Parse(await client.GetStringAsync("/api/state")).RootElement;

            Assert.Equal(
                """[{"deviceId":"P-101A","name":"Raw water intake A"},{"deviceId":"P-101B","name":"Raw water intake B"},{"deviceId":"P-201","name":"Filter feed"},{"deviceId":"P-301","name":"High service"}]""",
                state.GetProperty("devices").GetRawText());
        }
    }

    [Fact]
    public async Task Acknowledging_an_alert_that_is_not_active_is_a_conflict()
    {
        var (app, client) = await StartAsync();
        await using (app)
        using (client)
        {
            var response = await client.PostAsync("/api/alerts/P-101A/vibrationHigh/ack", null);

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("That alert is not active.", await response.Content.ReadAsStringAsync());
        }
    }

    [Theory]
    [InlineData("explosion")]
    [InlineData("3")]
    public async Task Acknowledging_an_alert_type_that_does_not_exist_is_not_found(string type)
    {
        var (app, client) = await StartAsync();
        await using (app)
        using (client)
        {
            var response = await client.PostAsync($"/api/alerts/P-101A/{type}/ack", null);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal($"Unknown alert type '{type}'.", await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task Stopping_the_host_stops_the_run()
    {
        var (app, client) = await StartAsync();
        var session = app.Services.GetRequiredService<MonitorSession>();
        using (client)
        {
            await app.StopAsync().WaitAsync(Timeout);
            await app.DisposeAsync();
        }

        Assert.False(session.GetState().Running);
    }

    [Fact]
    public async Task The_state_carries_the_limits_the_detector_alerts_on()
    {
        var (app, client) = await StartAsync();
        await using (app)
        using (client)
        {
            var limits = JsonDocument.Parse(await client.GetStringAsync("/api/state")).RootElement.GetProperty("limits");

            Assert.Equal(
                """{"pressure":100,"vibrationWarning":2.8,"vibrationCritical":7.1,"temperatureWarning":80,"temperatureCritical":95,"flowLow":150}""",
                limits.GetRawText());
        }
    }

    [Fact]
    public async Task The_insights_answer_before_anything_has_happened()
    {
        var (app, client) = await StartAsync();
        await using (app)
        using (client)
        {
            var insights = JsonDocument.Parse(await client.GetStringAsync("/api/insights")).RootElement;

            Assert.Equal(0, insights.GetProperty("trendHits").GetInt32());
            Assert.Equal(0, insights.GetProperty("acknowledged").GetInt32());
            Assert.Equal(JsonValueKind.Null, insights.GetProperty("averageLeadSeconds").ValueKind);
        }
    }

    [Theory]
    [InlineData("/api/history", 2)]
    [InlineData("/api/history?minutes=30", 8)]
    [InlineData("/api/history?minutes=120", 30)]
    [InlineData("/api/history?minutes=99999", 360)]
    public async Task With_no_database_the_history_is_empty_and_names_the_size_of_a_point(string path, int bucketSeconds)
    {
        var (app, client) = await StartAsync();
        await using (app)
        using (client)
        {
            var history = await client.GetStringAsync(path);

            Assert.Equal($$"""{"stored":false,"bucketSeconds":{{bucketSeconds}},"series":[],"alerts":[]}""", history);
        }
    }
}
