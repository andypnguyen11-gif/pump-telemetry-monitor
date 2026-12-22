using PumpTelemetry.LoadTest;

namespace PumpTelemetry.Tests;

public class LatencyRecorderTests
{
    [Fact]
    public void With_nothing_recorded_every_percentile_is_zero()
    {
        Assert.Equal(0, new LatencyRecorder().Percentile(99));
    }

    [Fact]
    public void A_percentile_is_the_upper_edge_of_the_bucket_that_reaches_it()
    {
        var recorder = new LatencyRecorder();
        for (var i = 0; i < 99; i++)
        {
            recorder.Record(0.25);
        }

        recorder.Record(7.0);

        // 0.25 ms falls in the bucket from 0.2 to 0.3, and 7.0 ms in the one from 7.0 to 7.1.
        Assert.Equal(0.3, recorder.Percentile(50), precision: 6);
        Assert.Equal(0.3, recorder.Percentile(99), precision: 6);
        Assert.Equal(7.1, recorder.Percentile(100), precision: 6);
    }

    [Fact]
    public void A_wait_beyond_the_last_bucket_is_counted_in_it()
    {
        var recorder = new LatencyRecorder();

        recorder.Record(60_000);

        Assert.Equal(10_000.1, recorder.Percentile(100), precision: 6);
    }
}
