using System.Globalization;
using Lattice.FakeDaemon;
using Lattice.PerfHarness;

if (args.Length < 5 && args.FirstOrDefault() != "setups")
{
    Console.Error.WriteLine("Usage: Lattice.PerfHarness <published-apphost> <0|1|10|30> <200|500|1000|2250|4500|9000|small|busy|all> <screening|full|scaling> <empty-output-directory> [start-port=39300] [messages-per-second=2] [--hosts 0,1,10,30 (scaling only)]");
    Console.Error.WriteLine(SetupOptions.Usage);
    return 1;
}
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
try
{
    if (args[0] == "setups")
        return await SetupExperiment.RunAsync(SetupOptions.Parse(args[1..]), stop.Token);
    int hosts = int.Parse(args[1], CultureInfo.InvariantCulture);
    int hostFlag = Array.IndexOf(args, "--hosts", 5);
    int positionalEnd = hostFlag < 0 ? args.Length : hostFlag;
    if (positionalEnd > 7 || (hostFlag >= 0 && (args[3] != "scaling" || hostFlag + 2 != args.Length)))
        throw new ArgumentException("Unexpected arguments or invalid --hosts option.");
    int[] hostCounts = hostFlag < 0 ? [hosts] : args[hostFlag + 1].Split(',').Select(h => int.Parse(h, CultureInfo.InvariantCulture)).ToArray();
    int startPort = positionalEnd > 5 ? int.Parse(args[5], CultureInfo.InvariantCulture) : 39300;
    double rate = positionalEnd > 6 ? double.Parse(args[6], CultureInfo.InvariantCulture) : 2;
    if (!(args[3] == "scaling" && args[2] == "all")) _ = Workload.TaskCount(args[2]);
    if (hosts is not (0 or 1 or 10 or 30)
        || args[3] is not ("screening" or "full" or "scaling") || startPort < 1 || startPort + hostCounts.Max() > 65536
        || !double.IsFinite(rate) || rate < 0)
        throw new ArgumentException("Invalid host count, load, mode, port range or message rate.");
    string executable = Path.GetFullPath(args[0]);
    if (!File.Exists(executable)) throw new FileNotFoundException("Published Lattice apphost not found.", executable);
    var options = new RunOptions(executable, hosts, args[2], args[3], Path.GetFullPath(args[4]), startPort, rate);
    if (args[3] == "scaling") await ScalingRun.RunAsync(options, hostCounts, stop.Token);
    else await MeasurementRun.RunAsync(options, stop.Token);
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    return 1;
}
