using PumpTelemetry.Dashboard;

namespace PumpTelemetry.Tests;

public class HostSettingsTests
{
    private static Func<string, string?> Environment(params (string Name, string Value)[] variables) =>
        name => variables.FirstOrDefault(v => v.Name == name).Value;

    [Fact]
    public void With_nothing_set_the_host_listens_on_the_local_address()
    {
        var settings = HostSettings.From(Environment());

        Assert.Equal("http://localhost:5180", settings.Url);
    }

    [Fact]
    public void A_port_makes_the_host_listen_on_every_interface()
    {
        var settings = HostSettings.From(Environment(("PORT", "8080")));

        Assert.Equal("http://0.0.0.0:8080", settings.Url);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("70000")]
    public void A_port_that_is_not_a_valid_number_is_refused(string port)
    {
        var error = Assert.Throws<InvalidOperationException>(() => HostSettings.From(Environment(("PORT", port))));

        Assert.Equal($"PORT must be a number from 1 to 65535, but was '{port}'.", error.Message);
    }
}
