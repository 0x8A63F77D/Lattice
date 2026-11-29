using System.Globalization;
using Lattice.PerfHarness;

if (args.Length is < 5 or > 7)
{
    Console.Error.WriteLine("Usage: Lattice.PerfHarness <published-apphost> <0|1|10|30> <small|busy> <screening|full> <empty-output-directory> [start-port=39300] [messages-per-second=2]");
    return 1;
}
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
try
{
    int hosts = int.Parse(args[1], CultureInfo.InvariantCulture);
    int startPort = args.Length > 5 ? int.Parse(args[5], CultureInfo.InvariantCulture) : 39300;
    double rate = args.Length > 6 ? double.Parse(args[6], CultureInfo.InvariantCulture) : 2;
    if (hosts is not (0 or 1 or 10 or 30) || args[2] is not ("small" or "busy")
        || args[3] is not ("screening" or "full") || startPort < 1 || startPort + hosts > 65536
        || !double.IsFinite(rate) || rate < 0)
        throw new ArgumentException("Invalid host count, load, mode, port range or message rate.");
    string executable = Path.GetFullPath(args[0]);
    if (!File.Exists(executable)) throw new FileNotFoundException("Published Lattice apphost not found.", executable);
    await MeasurementRun.RunAsync(new(executable, hosts, args[2], args[3], Path.GetFullPath(args[4]), startPort, rate), stop.Token);
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    return 1;
}
