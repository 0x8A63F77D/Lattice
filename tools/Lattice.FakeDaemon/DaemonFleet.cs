using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace Lattice.FakeDaemon;

/// <summary>Loopback-only deterministic BOINC peers; each port has independent connections.</summary>
public sealed class DaemonFleet : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly List<TcpListener> _listeners = [];
    private readonly List<Task> _acceptors = [];
    private readonly ConcurrentDictionary<long, Task> _connections = new();
    private readonly Workload _workload;
    private readonly string _password;
    private readonly double _messageRate;
    private readonly DateTimeOffset _epoch = DateTimeOffset.UtcNow;
    private readonly Stopwatch _elapsed = Stopwatch.StartNew();
    private long _connectionId;

    public IReadOnlyList<int> Ports => _listeners.Select(l => ((IPEndPoint)l.LocalEndpoint).Port).ToArray();

    public DaemonFleet(int startPort, int hosts, Workload workload, string password = "", double messageRate = 2)
    {
        if (hosts < 0 || startPort < 0 || startPort + (long)hosts - 1 > 65535)
            throw new ArgumentOutOfRangeException(nameof(hosts));
        if (!double.IsFinite(messageRate) || messageRate < 0)
            throw new ArgumentOutOfRangeException(nameof(messageRate));
        (_workload, _password, _messageRate) = (workload, password, messageRate);
        try
        {
            for (int i = 0; i < hosts; i++)
            {
                var listener = new TcpListener(IPAddress.Loopback, startPort == 0 ? 0 : startPort + i);
                listener.Start();
                _listeners.Add(listener);
                _acceptors.Add(AcceptAsync(listener));
            }
        }
        catch
        {
            _stop.Cancel();
            foreach (TcpListener listener in _listeners) listener.Stop();
            throw;
        }
    }

    private async Task AcceptAsync(TcpListener listener)
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(_stop.Token);
                long id = Interlocked.Increment(ref _connectionId);
                // A completion continuation is attached only after insertion; no completed
                // connection can be inserted after its removal (single owner per socket).
                Task task = ServeAsync(client);
                _connections[id] = task;
                _ = task.ContinueWith(completed => { _connections.TryRemove(id, out Task? ignored); },
                    CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (SocketException) when (_stop.IsCancellationRequested) { }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            string? nonce = null;
            bool authorized = _password.Length == 0;
            var frame = new MemoryStream();
            byte[] buffer = new byte[8192];
            try
            {
                NetworkStream stream = client.GetStream();
                while (await stream.ReadAsync(buffer, _stop.Token) is int read && read > 0)
                {
                    for (int i = 0; i < read; i++)
                    {
                        if (buffer[i] != 3)
                        {
                            frame.WriteByte(buffer[i]);
                            if (frame.Length > 1_048_576) throw new InvalidDataException("Request too large.");
                            continue;
                        }
                        XElement op = XElement.Parse(Encoding.UTF8.GetString(frame.GetBuffer(), 0, (int)frame.Length))
                            .Elements().Single();
                        frame.SetLength(0);
                        string reply;
                        if (op.Name == "auth1")
                        {
                            nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
                            reply = Workload.Reply(new XElement("nonce", nonce));
                        }
                        else if (op.Name == "auth2")
                        {
                            string? expected = nonce is null ? null : Convert.ToHexStringLower(
                                MD5.HashData(Encoding.UTF8.GetBytes(nonce + _password)));
                            authorized = expected is not null && string.Equals(expected,
                                (string?)op.Element("nonce_hash"), StringComparison.OrdinalIgnoreCase);
                            nonce = null;
                            reply = Workload.Reply(new XElement(authorized ? "authorized" : "unauthorized"));
                        }
                        else
                            reply = authorized ? Reply(op) : Workload.Reply(new XElement("unauthorized"));
                        await stream.WriteAsync(Encoding.UTF8.GetBytes(reply + '\x03'), _stop.Token);
                    }
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or SocketException or System.Xml.XmlException or InvalidOperationException)
            {
                Console.Error.WriteLine($"FakeDaemon connection closed: {ex.Message}");
            }
            finally { frame.Dispose(); }
        }
    }

    private string Reply(XElement op) => op.Name.LocalName switch
    {
        "exchange_versions" => Workload.Reply(new XElement("server_version",
            new XElement("major", 8), new XElement("minor", 0), new XElement("release", 4))),
        "get_state" => _workload.State,
        // BOINC cs_statefile.cpp::write_tasks_gui selects active_tasks, not all downloaded tasks.
        "get_results" => IsTrue(op.Element("active_only")) ? _workload.ActiveResults : _workload.Results,
        "get_project_status" => _workload.Projects,
        "get_messages" => Workload.Messages((int?)op.Element("seqno") ?? 0, _elapsed.Elapsed, _messageRate, _epoch),
        "get_cc_status" => _workload.Status,
        "get_file_transfers" => _workload.Transfers,
        "get_statistics" => _workload.Statistics,
        // Measurement peers are read-only: unexpected operations fail structurally.
        _ => Workload.Reply(new XElement("error", "Unsupported operation in measurement daemon")),
    };

    private static bool IsTrue(XElement? value) => value is not null &&
        (value.Value.Trim() is "" or "1" || value.Value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase));

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        foreach (TcpListener listener in _listeners) listener.Stop();
        await Task.WhenAll(_acceptors);
        await Task.WhenAll(_connections.Values);
        _stop.Dispose();
    }
}
