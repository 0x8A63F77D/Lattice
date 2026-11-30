namespace Lattice.PerfHarness;

public sealed record ScalingSample(double X, double Y);
public sealed record ScalingSlope(int SampleCount, double PerUnit);

public static class ScalingMeasurements
{
    public static ScalingSlope? Fit(IReadOnlyList<ScalingSample> samples, double unit)
    {
        if (samples.Count < 3) return null;
        double x = samples.Average(p => p.X), y = samples.Average(p => p.Y);
        double variance = samples.Sum(p => (p.X - x) * (p.X - x));
        if (variance == 0) return null;
        return new(samples.Count, unit * samples.Sum(p => (p.X - x) * (p.Y - y)) / variance);
    }

    public static IReadOnlyList<(int Hosts, int Tasks)> Plan(string load, IReadOnlyList<int> hosts)
    {
        if (hosts.Count == 0 || hosts.Any(h => h is not (0 or 1 or 10 or 30)))
            throw new ArgumentException("Scaling hosts must be a nonempty subset of 0,1,10,30.");
        int[] tasks = load == "all" ? Lattice.FakeDaemon.Workload.TaskTiers.ToArray()
            : [Lattice.FakeDaemon.Workload.TaskCount(load)];
        return hosts.Distinct().Order().SelectMany(h => tasks.Select(t => (h, t))).ToArray();
    }
}
