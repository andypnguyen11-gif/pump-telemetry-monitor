namespace PumpTelemetry.Dashboard;

/// <summary>
/// Everything the host reads from its environment. The core app has no settings outside its code; the
/// host needs a few, because where it listens and what it connects to differ between a laptop and a container.
/// </summary>
public sealed record HostSettings
{
    public const string LocalUrl = "http://localhost:5180";

    /// <summary>Where the web server listens. A container is given PORT and must accept traffic from outside itself.</summary>
    public string Url { get; init; } = LocalUrl;

    /// <summary>Reads the settings through <paramref name="get"/>, which returns null for a name that is not set.</summary>
    public static HostSettings From(Func<string, string?> get)
    {
        var settings = new HostSettings();

        if (get("PORT") is { Length: > 0 } port)
        {
            if (!int.TryParse(port, out var number) || number is < 1 or > 65535)
            {
                throw new InvalidOperationException($"PORT must be a number from 1 to 65535, but was '{port}'.");
            }

            settings = settings with { Url = $"http://0.0.0.0:{number}" };
        }

        return settings;
    }
}
