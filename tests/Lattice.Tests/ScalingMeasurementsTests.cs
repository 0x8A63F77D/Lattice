using Lattice.PerfHarness;
using Xunit;

namespace Lattice.Tests;

public class ScalingMeasurementsTests
{
    [Fact]
    public void Scaling_point_has_only_the_short_steady_state_window()
    {
        var protocol = MeasurementProtocol.ForMode("scaling-point");
        Assert.Equal(10, protocol.WarmupSeconds);
        Assert.Equal(30, protocol.PollingSeconds);
        Assert.Null(protocol.MemoryAtSeconds);
    }

    [Fact]
    public void Matrix_represents_both_task_and_host_scaling_without_duplicate_launches()
    {
        Assert.Equal(new[] { (0, 4500), (1, 4500), (10, 4500), (30, 4500) },
            ScalingMeasurements.Plan("busy", [0, 1, 10, 30, 1]));
        Assert.Equal(6, ScalingMeasurements.Plan("all", [1]).Count);
        Assert.Equal(24, ScalingMeasurements.Plan("all", [0, 1, 10, 30]).Count);
        Assert.Throws<ArgumentException>(() => ScalingMeasurements.Plan("all", [2]));
    }

    [Fact]
    public void Least_squares_reports_per_thousand_tasks_with_actual_point_count()
    {
        var result = ScalingMeasurements.Fit([new(200, 17), new(1000, 21), new(4500, 38.5)], 1000);
        Assert.NotNull(result);
        Assert.Equal(3, result.SampleCount);
        Assert.Equal(5, result.PerUnit, 8);
    }

    [Fact]
    public void Noisy_data_uses_covariance_not_first_last_difference()
    {
        var result = ScalingMeasurements.Fit([new(0, 1), new(1, 10), new(3, 4)], 1);
        Assert.NotNull(result);
        Assert.Equal(3.0 / 7, result.PerUnit, 8);
    }

    [Fact]
    public void Fewer_than_three_points_or_no_x_variance_has_no_slope()
    {
        Assert.Null(ScalingMeasurements.Fit([], 1000));
        Assert.Null(ScalingMeasurements.Fit([new(1, 2)], 1000));
        Assert.Null(ScalingMeasurements.Fit([new(1, 2), new(2, 4)], 1000));
        Assert.Null(ScalingMeasurements.Fit([new(1, 2), new(1, 4), new(1, 8)], 1000));
    }
}
