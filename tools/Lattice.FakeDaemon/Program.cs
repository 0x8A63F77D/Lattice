using System.Globalization;
using System.Text;
using Lattice.FakeDaemon;

if (args.Length is < 3 or > 5)
{
    Console.Error.WriteLine("Usage: Lattice.FakeDaemon <start-port> <hosts> <200|500|1000|2250|4500|9000|small|busy> [password] [messages-per-second]");
    return 1;
}
try
{
    Workload workload = Workload.Create(args[2]);
    await using var fleet = new DaemonFleet(int.Parse(args[0], CultureInfo.InvariantCulture),
        int.Parse(args[1], CultureInfo.InvariantCulture), workload, args.ElementAtOrDefault(3) ?? "",
        args.Length > 4 ? double.Parse(args[4], CultureInfo.InvariantCulture) : 2);
    Console.WriteLine($"READY ports={args[0]} hosts={args[1]} load={args[2]} get_state_bytes={Encoding.UTF8.GetByteCount(workload.State)}");
    var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; done.TrySetResult(); };
    await done.Task;
    return 0;
}
catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or System.Net.Sockets.SocketException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
